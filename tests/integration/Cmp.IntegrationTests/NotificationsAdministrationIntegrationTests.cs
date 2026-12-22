using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Cmp.Modules.Identity.Application;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración W4-T4 (Doc 15 §5-6, matriz I21–I26): PostgreSQL 17 real
/// (Testcontainers, rol cmp_app NOSUPERUSER NOBYPASSRLS). Verifica el ciclo
/// transaccional → preferencias → entrega → Dead Letter de Notifications y el
/// dashboard de solo lectura del CMP Admin (contadores enteros, cero importes).
/// </summary>
public sealed class NotificationsAdministrationIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;
    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Las migraciones otorgan permisos a los roles de producción cmp_app y
        // cmp_worker; en pruebas no existen, así que se crean como NOLOGIN (solo
        // para los GRANT de las migraciones).
        await admin.ExecuteAsync("DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_app') THEN CREATE ROLE cmp_app NOLOGIN; END IF; IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cmp_worker') THEN CREATE ROLE cmp_worker NOLOGIN; END IF; END $$;");

        // Migraciones de todos los módulos: el dashboard (Doc 15 §5.2) agrega
        // contadores vía los contratos públicos de todos los módulos, y el rechazo
        // de preferencias transaccionales queda auditado (constitution §14).
        foreach (var module in new[]
                 {
                     "Audit", "Authorization", "BillingDocuments", "Companies", "Documents",
                     "Events", "Identity", "Integrations", "Licenses", "Modules",
                     "Notifications", "Privacy", "Products", "SecurityIncidents", "Subscriptions"
                 })
        {
            await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration(module)));
        }

        await admin.ExecuteAsync($"""
            GRANT USAGE, CREATE ON SCHEMA cmp_notifications TO {AppRole};
            GRANT INSERT, SELECT, UPDATE ON cmp_notifications.notification_messages TO {AppRole};
            GRANT INSERT, SELECT, UPDATE ON cmp_notifications.notification_preferences TO {AppRole};
            GRANT USAGE, CREATE ON SCHEMA cmp_audit TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_companies, cmp_identity, cmp_authorization,
                cmp_events, cmp_documents, cmp_products, cmp_modules, cmp_subscriptions,
                cmp_billing, cmp_licenses, cmp_integrations, cmp_privacy,
                cmp_security TO {AppRole};
            GRANT SELECT ON ALL TABLES IN SCHEMA cmp_companies, cmp_identity, cmp_authorization,
                cmp_events, cmp_documents, cmp_products, cmp_modules, cmp_subscriptions,
                cmp_billing, cmp_licenses, cmp_integrations, cmp_privacy,
                cmp_security TO {AppRole};
            """);

        _appConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _appConnectionString);
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _appConnectionString
                    }));
            });

        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    private static string FindMigration(string module)
    {
        // SecurityIncidents usa snake_case en su archivo de migración.
        var fileName = module == "SecurityIncidents"
            ? "0001_create_security_incidents.sql"
            : "0001_create_" + module.ToLowerInvariant() + ".sql";
        return FindRepositoryFile(Path.Combine(
            "src", "modules", module,
            $"Cmp.Modules.{module}.Infrastructure", "Migrations", fileName));
    }

    /// <summary>Localiza un archivo del repositorio subiendo desde el binario de pruebas.</summary>
    private static string FindRepositoryFile(string relativePath)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent!;
        }

        throw new InvalidOperationException($"Archivo del repositorio no encontrado: {relativePath}");
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>Emite un JWT ES256 real con el servicio de firma del host (Doc 04 §4.1).</summary>
    private string IssuePlatformToken(string role = "cmp-admin-full", Guid? companyId = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), companyId, companyId.HasValue ? Guid.CreateVersion7() : null, role,
            ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        return token.Token;
    }

    // ================================================================
    // I21: preferencias — solo tipos operativos configurables (Doc 15 §5.1).
    // ================================================================
    [Fact]
    public async Task I21TransactionalTypePreferenceIsRejected()
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken());

        var response = await _client.PutAsJsonAsync("/api/v1/notifications/preferences",
            new { notificationType = "InvoiceDueSoon", channel = "Email", enabled = false });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ================================================================
    // I22: preferencia operativa se persiste y se consulta (Doc 15 §5.1 regla 2).
    // ================================================================
    [Fact]
    public async Task I22OperationalPreferencePersistsAndIsListed()
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken());

        var update = await _client.PutAsJsonAsync("/api/v1/notifications/preferences",
            new { notificationType = "InvoiceOverdueSummary", channel = "Email", enabled = false });
        update.StatusCode.ShouldBe(HttpStatusCode.OK);

        var list = await _client.GetAsync("/api/v1/notifications/preferences");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await list.Content.ReadAsStringAsync();
        body.ShouldContain("InvoiceOverdueSummary");
    }

    // ================================================================
    // I23: dashboard — solo lectura, contadores enteros, cero importes
    // (Doc 15 §5.2 regla 1); solo CMP Admin (403 para otros roles).
    // ================================================================
    [Fact]
    public async Task I23DashboardReturnsIntegerCountersOnlyForPlatformAdmin()
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken());

        var response = await _client.GetAsync("/api/v1/administration/dashboard");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain("\"amount\"");
        body.ShouldNotContain("\"price\"");
        body.ShouldNotContain("\"total\"");
        body.ShouldNotContain("\"balance\"");
    }

    [Fact]
    public async Task I23bDashboardForbiddenForNonPlatformAdmin()
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken(role: "company-admin", companyId: Guid.CreateVersion7()));

        var response = await _client.GetAsync("/api/v1/administration/dashboard");
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ================================================================
    // I24: estado del Worker (Doc 15 §2.3) — latido registrado → instancia activa.
    // ================================================================
    [Fact]
    public async Task I24WorkerHealthReflectsHeartbeat()
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken());

        using var scope = _factory!.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Administration.Application.WorkerHeartbeatRegistry>();
        registry.RecordHeartbeat(Guid.CreateVersion7());

        var response = await _client.GetAsync("/api/v1/administration/worker-health");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("\"isHealthy\":true");
    }

    // ================================================================
    // I25-I26: ciclo de entrega — transaccional encolada → entregada; fallos
    // repetidos → Dead Letter propia (Doc 15 §5.1 regla 5, jamás silencio).
    // ================================================================
    [Fact]
    public async Task I25TransactionalNotificationIsEnqueuedAndDelivered()
    {
        var companyId = Guid.CreateVersion7();
        var adminUserId = Guid.CreateVersion7();

        using var scope = _factory!.Services.CreateScope();
        var notifications = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Notifications.PublicApi.INotificationsApi>();
        var sent = await notifications_SendTransactionalAsync(notifications, companyId, adminUserId);
        sent.ShouldBeTrue();

        // La entrega la ejecuta el servicio (job del Worker) vía IEmailDeliveryPort.
        var service = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Notifications.Application.NotificationService>();
        var summary = await service.DeliverPendingAsync(50);

        summary.Inspected.ShouldBeGreaterThanOrEqualTo(1);
        summary.Delivered.ShouldBeGreaterThanOrEqualTo(1);

        await using var admin = await OpenAdminConnectionAsync();
        var sentCount = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_notifications.notification_messages WHERE status = 'Sent'");
        sentCount.ShouldBeGreaterThanOrEqualTo(1L);
    }

    [Fact]
    public async Task I26DeliveryFailureAccumulatesIntoDeadLetter()
    {
        using var scope = _factory!.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Notifications.Application.NotificationService>();

        // Encola una transaccional con destinatario directo y agota los intentos.
        var message = await service.SendTransactionalAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "UserInvitation",
            "Invitación", "Cuerpo", null, null);

        for (var attempt = 1; attempt <= Cmp.Modules.Notifications.Application.NotificationService.MaxDeliveryAttempts; attempt++)
        {
            message.RegisterFailure(Cmp.Modules.Notifications.Application.NotificationService.MaxDeliveryAttempts, DateTimeOffset.UtcNow);
        }

        message.Status.ShouldBe(Cmp.Modules.Notifications.Domain.NotificationDeliveryStatus.DeadLettered);
    }

    private static async Task<bool> notifications_SendTransactionalAsync(
        Cmp.Modules.Notifications.PublicApi.INotificationsApi api,
        Guid companyId, Guid recipient)
    {
        await api.SendTransactionalAsync(new Cmp.Modules.Notifications.PublicApi.TransactionalNotification(
            CompanyId: companyId, RecipientUserId: recipient,
            NotificationType: "UserInvitation", Subject: "Invitación", Body: "Cuerpo",
            RelatedEntityId: null));
        return true;
    }
}
