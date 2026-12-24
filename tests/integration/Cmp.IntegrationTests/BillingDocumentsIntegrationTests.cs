using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Identity.Application;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración de BillingDocuments (Doc 08 §7.4, constitution §9):
/// PostgreSQL 17 real (Testcontainers, rol NOSUPERUSER NOBYPASSRLS). Verifica el
/// flujo completo registro → pago → anulación con hueco de cobertura, el RLS
/// multi-tenant por company_id y la persistencia de eventos en el Outbox.
/// </summary>
public sealed class BillingDocumentsIntegrationTests : IAsyncLifetime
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

        // Migraciones: Companies (empresa), Subscriptions (suscripciones),
        // Audit (auditoría), Events (Outbox) y BillingDocuments.
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Companies")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Subscriptions")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("BillingDocuments")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_companies TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_companies TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_subscriptions TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_subscriptions TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_audit TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_events TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON cmp_events.outbox_messages TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_billing TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_billing TO {AppRole};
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
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Debug));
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

    /// <summary>Emite un JWT ES256 real con el servicio de firma del host (Doc 04 §4.1).</summary>
    private string IssuePlatformToken(string role = "CMP Admin Full", Guid? companyId = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), companyId, companyId.HasValue ? Guid.CreateVersion7() : null, role,
            ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        return token.Token;
    }

    private void AuthenticateAs(string role = "CMP Admin Full", Guid? companyId = null)
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken(role, companyId));
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task<Guid> RegisterInvoiceAsync(Guid companyId, string externalRef)
    {
        AuthenticateAs(companyId: companyId);
        var response = await _client.PostAsJsonAsync("/api/v1/billing-documents", new
        {
            companyId,
            externalDocumentRef = externalRef,
            issuedAt = DateTimeOffset.UtcNow,
            dueAt = DateTimeOffset.UtcNow.AddDays(30),
            items = new[]
            {
                new
                {
                    subscriptionId = Guid.CreateVersion7(),
                    moduleId = Guid.CreateVersion7(),
                    coverageStartAt = DateTimeOffset.UtcNow,
                    coverageEndAt = DateTimeOffset.UtcNow.AddMonths(1),
                }
            }
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetGuid();
    }

    // ================================================================
    // I1: registro de factura end-to-end → 201 + fila en cmp_billing con RLS.
    // ================================================================
    [Fact]
    public async Task I1RegisterInvoicePersistsRowWithRls()
    {
        var companyId = Guid.CreateVersion7();
        AuthenticateAs(companyId: companyId);

        var response = await _client.PostAsJsonAsync("/api/v1/billing-documents", new
        {
            companyId,
            externalDocumentRef = "FAC-E2E-001",
            issuedAt = DateTimeOffset.UtcNow,
            dueAt = DateTimeOffset.UtcNow.AddDays(30),
            items = new[]
            {
                new
                {
                    subscriptionId = Guid.CreateVersion7(),
                    moduleId = Guid.CreateVersion7(),
                    coverageStartAt = DateTimeOffset.UtcNow,
                    coverageEndAt = DateTimeOffset.UtcNow.AddMonths(1),
                }
            }
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var invoiceId = body.GetProperty("id").GetGuid();

        await using var admin = await OpenAdminConnectionAsync();
        var count = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_billing.invoices WHERE id = @id", new { id = invoiceId });
        count.ShouldBe(1);
    }

    // ================================================================
    // I2: referencia externa duplicada → 409 (I-7).
    // ================================================================
    [Fact]
    public async Task I2DuplicateExternalRefReturns409()
    {
        var companyId = Guid.CreateVersion7();
        AuthenticateAs(companyId: companyId);
        var request = new
        {
            companyId,
            externalDocumentRef = "FAC-E2E-DUP",
            issuedAt = DateTimeOffset.UtcNow,
            dueAt = DateTimeOffset.UtcNow.AddDays(30),
            items = new[]
            {
                new
                {
                    subscriptionId = Guid.CreateVersion7(),
                    moduleId = Guid.CreateVersion7(),
                    coverageStartAt = DateTimeOffset.UtcNow,
                    coverageEndAt = DateTimeOffset.UtcNow.AddMonths(1),
                }
            }
        };

        (await _client.PostAsJsonAsync("/api/v1/billing-documents", request)).StatusCode
            .ShouldBe(HttpStatusCode.Created);
        (await _client.PostAsJsonAsync("/api/v1/billing-documents", request)).StatusCode
            .ShouldBe(HttpStatusCode.Conflict);
    }

    // I3: RLS — la empresa B no ve la factura de la empresa A (404 anti-enumeración).
    [Fact]
    public async Task I3CrossTenantInvoiceIsNotVisible()
    {
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var invoiceId = await RegisterInvoiceAsync(companyA, "FAC-E2E-RLS");

        // Rol NO administrador de plataforma: el RLS aplica sin bypass.
        AuthenticateAs(role: "company-admin", companyId: companyB);
        var response = await _client.GetAsync($"/api/v1/billing-documents/{invoiceId}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // I4: anulación de factura Paid → evento en Outbox con hueco de cobertura.
    [Fact]
    public async Task I4VoidPaidInvoiceEnqueuesOutboxEvent()
    {
        var companyId = Guid.CreateVersion7();
        var invoiceId = await RegisterInvoiceAsync(companyId, "FAC-E2E-OUTBOX");

        AuthenticateAs(companyId: companyId);
        (await _client.PostAsJsonAsync($"/api/v1/billing-documents/{invoiceId}/mark-as-paid", new
        {
            paidAt = DateTimeOffset.UtcNow
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var voidResponse = await _client.PostAsJsonAsync($"/api/v1/billing-documents/{invoiceId}/void", new
        {
            reason = "corrección de datos",
            specialAdministrativeConfirmation = true
        });
        voidResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var admin = await OpenAdminConnectionAsync();
        var eventTypes = await admin.QueryAsync<string>(
            "SELECT event_type FROM cmp_events.outbox_messages WHERE event_type LIKE 'Invoice%' ORDER BY created_at");
        eventTypes.ToList().ShouldContain("InvoicePaid");
        // La única factura pagada cubría el período: anularla descubre un hueco
        // completo y emite la variante de alta prioridad (Doc 08 §4.3).
        eventTypes.ToList().ShouldContain("InvoiceVoidedCoverageGap");
    }
}
