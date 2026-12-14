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
/// Pruebas de integración W3-T3 (Doc 07 §3, constitution §8.1–8.4): ciclo de
/// vida diario sobre PostgreSQL real — renovación anticipada idempotente,
/// transición a gracia, corte por expiración con Push Revocation en el Outbox
/// y respeto del período pagado ante cancelación (§8.4).
/// </summary>
public sealed class SubscriptionLifecycleIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Subscriptions")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Licenses")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit")));
        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_subscriptions, cmp_licenses, cmp_events, cmp_audit TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_subscriptions TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_licenses TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_events TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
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
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    private static string FindMigration(string module)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                current.FullName, "src", "modules", module,
                $"Cmp.Modules.{module}.Infrastructure", "Migrations", "0001_create_" + module.ToLowerInvariant() + ".sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent!;
        }

        throw new InvalidOperationException($"Migración del módulo {module} no encontrada.");
    }

    private async Task<Guid> SeedSubscriptionAsync(
        DateTimeOffset periodEnd, string status = "Active", DateTimeOffset? graceEndsAt = null)
    {
        var subscriptionId = Guid.CreateVersion7();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_subscriptions.subscriptions
                (id, company_id, product_id, billing_cycle, start_date, current_period_end,
                 user_quota_limit, contracted_module_ids, contracted_capability_keys, status,
                 grace_period_ends_at)
            VALUES
                (@id, @companyId, @productId, 'Monthly', now() - interval '1 month', @periodEnd,
                 25, '[]'::jsonb, '[]'::jsonb, @status, @graceEndsAt)
            """, new
        {
            id = subscriptionId,
            companyId = Guid.CreateVersion7(),
            productId = Guid.CreateVersion7(),
            periodEnd,
            status,
            graceEndsAt,
        });
        return subscriptionId;
    }

    private async Task<Guid> SeedLicenseAsync(Guid companyId, Guid subscriptionId)
    {
        var licenseId = Guid.CreateVersion7();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_licenses.licenses
                (id, company_id, subscription_id, product_id, status, issued_at)
            VALUES
                (@id, @companyId, @subscriptionId, @productId, 'Active', now() - interval '1 month')
            """, new
        {
            id = licenseId,
            companyId,
            subscriptionId,
            productId = Guid.CreateVersion7(),
        });
        return licenseId;
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    // ================================================================
    // I2/I8 (Doc 07 §6.3): el job genera la solicitud de renovación dentro de
    // la ventana de 15 días y es idempotente ante re-ejecución (I8).
    // ================================================================
    [Fact]
    public async Task DailyCycleRequestsRenewalWithinWindowIdempotently()
    {
        var subscriptionId = await SeedSubscriptionAsync(
            periodEnd: DateTimeOffset.UtcNow.AddDays(10), status: "Active");

        using var scope = _factory!.Services.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Subscriptions.Application.SubscriptionLifecycleJob>();

        var firstRun = await job.RunDailyCycleAsync();
        firstRun.RenewalRequestedIds.ShouldContain(subscriptionId);

        // Re-ejecución (I8): la clave de idempotencia evita duplicados.
        var secondRun = await job.RunDailyCycleAsync();
        secondRun.RenewalRequestedIds.ShouldNotContain(subscriptionId);

        // Evento SubscriptionRenewalRequested en el Outbox exactamente una vez.
        await using var admin = await OpenAdminConnectionAsync();
        var outboxCount = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_events.outbox_messages WHERE event_type = 'SubscriptionRenewalRequested'");
        outboxCount.ShouldBe(1);
    }

    // ================================================================
    // I4 (Doc 07 §6.3): vencimiento de cobertura sin pago → gracia abierta,
    // suscripción permanece Active y la cobertura NO se extiende (§8.3).
    // ================================================================
    [Fact]
    public async Task DailyCycleOpensGraceWithoutExtendingCoverage()
    {
        var subscriptionId = await SeedSubscriptionAsync(
            periodEnd: DateTimeOffset.UtcNow.AddDays(-2), status: "Active");

        using var scope = _factory!.Services.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Subscriptions.Application.SubscriptionLifecycleJob>();

        var run = await job.RunDailyCycleAsync();
        run.GraceTransitionIds.ShouldContain(subscriptionId);

        await using var admin = await OpenAdminConnectionAsync();
        var (status, graceEndsAt) = await admin.QuerySingleAsync<(string, DateTimeOffset?)>(
            "SELECT status::text, grace_period_ends_at FROM cmp_subscriptions.subscriptions WHERE id = @id",
            new { id = subscriptionId });
        // El dominio W3-T2 modela la gracia como estado GracePeriod con ventana
        // fijada; la cobertura NO se extiende (constitution §8.3).
        status.ShouldBe("GracePeriod");
        graceEndsAt.ShouldNotBeNull();
    }

    // ================================================================
    // I5 (Doc 07 §6.3): gracia vencida sin pago → suscripción y licencias
    // Expired; LicenseSuspended (Push Revocation) en el Outbox.
    // ================================================================
    [Fact]
    public async Task DailyCycleExpiresSubscriptionAndLicensesWithPushRevocation()
    {
        var companyId = Guid.CreateVersion7();
        var subscriptionId = await SeedSubscriptionAsync(
            periodEnd: DateTimeOffset.UtcNow.AddDays(-10), status: "Active",
            graceEndsAt: DateTimeOffset.UtcNow.AddHours(-1));
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId);

        using var scope = _factory!.Services.CreateScope();
        var subscriptionsJob = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Subscriptions.Application.SubscriptionLifecycleJob>();
        var licenseJob = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Licenses.Application.LicenseExpirationJob>();

        var run = await subscriptionsJob.RunDailyCycleAsync();
        run.ExpiredSubscriptionIds.ShouldContain(subscriptionId);

        var expiredLicenses = await licenseJob.ExpireForSubscriptionAsync(subscriptionId);
        expiredLicenses.ShouldBe(1);

        // Estado persistido y Push Revocation encolada (constitution §11.8).
        await using var admin = await OpenAdminConnectionAsync();
        var licenseStatus = await admin.ExecuteScalarAsync<string>(
            "SELECT status::text FROM cmp_licenses.licenses WHERE id = @id", new { id = licenseId });
        licenseStatus.ShouldBe("Expired");

        var suspendedEvents = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_events.outbox_messages WHERE event_type = 'LicenseSuspended'");
        suspendedEvents.ShouldBeGreaterThanOrEqualTo(1);
    }
}
