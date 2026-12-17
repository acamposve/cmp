extern alias WorkerRef;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.PublicApi;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Cmp.Modules.Events.Infrastructure;
using Cmp.Modules.Events.PublicApi;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using WorkerRef::Cmp.Worker;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración W3-T5 (Doc 08 §5–7): PostgreSQL 17 real (Testcontainers,
/// rol sin bypass), motor de estado comercial, job idempotente, consumo de los
/// eventos de mora en el Worker, suspensión/reactivación de empresa y licencias,
/// endpoint de solo lectura y webhook HMAC de CompanyDelinquencyTriggered.
/// </summary>
public sealed class CommercialStatusIntegrationTests : IAsyncLifetime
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

        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Companies", "0001_create_companies.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Subscriptions", "0001_create_subscriptions.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Licenses", "0001_create_licenses.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit", "0001_create_audit.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events", "0001_create_events.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("BillingDocuments", "0001_create_billingdocuments.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("BillingDocuments", "0002_commercial_status_evaluations.sql")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_companies, cmp_subscriptions, cmp_licenses, cmp_audit, cmp_events, cmp_billing TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_companies TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_subscriptions TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_licenses TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_billing TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_events TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON cmp_audit.chain_checkpoints TO {AppRole};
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

    private static string FindMigration(string module, string fileName)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                current.FullName, "src", "modules", module,
                $"Cmp.Modules.{module}.Infrastructure", "Migrations", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent!;
        }

        throw new InvalidOperationException($"Migración {fileName} del módulo {module} no encontrada.");
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private string IssuePlatformToken(string role = "cmp-admin-full", Guid? companyId = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), companyId, companyId.HasValue ? Guid.CreateVersion7() : null, role,
            ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        return token.Token;
    }

    private void AuthenticateAs(string role = "cmp-admin-full", Guid? companyId = null)
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken(role, companyId));
    }

    private async Task<Guid> SeedCompanyAsync(string status = "Active")
    {
        var companyId = Guid.CreateVersion7();
        var companyStatus = status == "Active" ? (short)1 : (short)2;
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_companies.companies
                (id, company_id, tax_identification, legal_name, trade_name, country,
                 address, phone, contact_email, status, registered_at)
            VALUES
                (@id, @id, @tax, @legal, @legal, 'UY', 'Calle 123',
                 '+59899111222', 'contacto@empresa.uy', @status, now())
            """, new
        {
            id = companyId,
            tax = $"2{Guid.NewGuid():N}"[..12],
            legal = $"Empresa {companyId:N}"[..20],
            status = companyStatus,
        });
        return companyId;
    }

    private async Task<(Guid SubscriptionId, Guid ProductId)> SeedSubscriptionAsync(Guid companyId)
    {
        var subscriptionId = Guid.CreateVersion7();
        var productId = Guid.CreateVersion7();
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_subscriptions.subscriptions
                (id, company_id, product_id, billing_cycle, start_date, current_period_end,
                 user_quota_limit, contracted_module_ids, contracted_capability_keys, status, created_at)
            VALUES
                (@id, @companyId, @productId, 'Monthly', now() - interval '1 month',
                 now() + interval '1 month', 10, '[]'::jsonb, '[]'::jsonb, 'Active', now())
            """, new { id = subscriptionId, companyId, productId });
        return (subscriptionId, productId);
    }

    private async Task<Guid> SeedLicenseAsync(Guid companyId, Guid subscriptionId, Guid productId)
    {
        var licenseId = Guid.CreateVersion7();
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_licenses.licenses
                (id, company_id, subscription_id, product_id, status, issued_at)
            VALUES
                (@id, @companyId, @subscriptionId, @productId, 'Active', now() - interval '1 month')
            """, new { id = licenseId, companyId, subscriptionId, productId });
        return licenseId;
    }

    private async Task<Guid> RegisterInvoiceAsync(
        Guid companyId,
        Guid subscriptionId,
        Guid moduleId,
        string externalRef,
        DateTimeOffset issuedAt,
        DateTimeOffset dueAt,
        DateTimeOffset coverageStartAt,
        DateTimeOffset coverageEndAt)
    {
        AuthenticateAs(companyId: companyId);
        var response = await _client.PostAsJsonAsync("/api/v1/billing-documents", new
        {
            companyId,
            externalDocumentRef = externalRef,
            issuedAt,
            dueAt,
            items = new[]
            {
                new
                {
                    subscriptionId,
                    moduleId,
                    coverageStartAt,
                    coverageEndAt,
                }
            }
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetGuid();
    }

    private async Task MarkInvoicePaidAsync(Guid companyId, Guid invoiceId)
    {
        AuthenticateAs(companyId: companyId);
        var response = await _client.PostAsJsonAsync($"/api/v1/billing-documents/{invoiceId}/mark-as-paid", new
        {
            paidAt = DateTimeOffset.UtcNow
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task VoidInvoiceAsync(Guid companyId, Guid invoiceId, bool specialConfirmation = false)
    {
        AuthenticateAs(companyId: companyId);
        var response = await _client.PostAsJsonAsync($"/api/v1/billing-documents/{invoiceId}/void", new
        {
            reason = "corrección de datos",
            specialAdministrativeConfirmation = specialConfirmation
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task RunHourlyAsync()
    {
        using var scope = _factory!.Services.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<CommercialStatusEvaluationJob>();
        await job.RunHourlyAsync();
    }

    /// <summary>
    /// Ejecuta el Outbox como el Worker: reclama mensajes, publica a los handlers
    /// internos (facturas, mora, licencias, cobertura) y persiste sus comandos.
    /// Repite ciclos porque un handler puede encolar nuevos eventos.
    /// </summary>
    private async Task<int> ProcessOutboxAsync(int maxCycles = 12)
    {
        var total = 0;
        for (var cycle = 0; cycle < maxCycles; cycle++)
        {
            using var scope = _factory!.Services.CreateScope();
            var sp = scope.ServiceProvider;
            var handlers = new List<IEventHandler<IntegrationEventEnvelope>>
            {
                new InvoiceCommercialStatusConsumer(sp.GetRequiredService<CommercialStatusEvaluationJob>()),
                CreateCompanyDelinquencyConsumer(sp),
                new InvoicePaidLicenseConsumer(
                    sp.GetRequiredService<IBillingDocumentsApi>(),
                    sp.GetRequiredService<ICompaniesApi>(),
                    sp.GetRequiredService<ISubscriptionsApi>(),
                    sp.GetRequiredService<ICommandHandler<IssueLicenseCommand, Guid>>(),
                    sp.GetRequiredService<IUnitOfWork>(),
                    NullLogger<InvoicePaidLicenseConsumer>.Instance),
                new InvoiceVoidedCoverageGapConsumer(
                    sp.GetRequiredService<ISubscriptionsApi>(),
                    sp.GetRequiredService<ILicensesApi>(),
                    sp.GetRequiredService<ICommandHandler<SuspendLicenseCommand>>(),
                    sp.GetRequiredService<IUnitOfWork>(),
                    NullLogger<InvoiceVoidedCoverageGapConsumer>.Instance),
            };
            var dispatcher = new OutboxDispatcherJob(
                sp.GetRequiredService<IOutboxMessageRepository>(),
                sp.GetRequiredService<IWebhookSubscriptionRepository>(),
                sp.GetRequiredService<IWebhookDeliveryRepository>(),
                sp.GetRequiredService<TimeProvider>(),
                new InMemoryEventBus(handlers));
            var accessor = sp.GetRequiredService<ITenantContextAccessor>();
            accessor.SetContext(new TenantContext(null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
            int processed;
            try
            {
                processed = await dispatcher.RunAsync(100);
            }
            finally
            {
                accessor.SetContext(TenantContext.Empty);
            }

            total += processed;
            if (processed == 0)
            {
                break;
            }
        }

        return total;
    }

    private static CompanyDelinquencyEventConsumer CreateCompanyDelinquencyConsumer(IServiceProvider sp)
        => new(
            sp.GetRequiredService<ICommandHandler<SuspendCompanyForDelinquencyCommand>>(),
            sp.GetRequiredService<ICommandHandler<ReactivateCompanyFromDelinquencyCommand>>(),
            sp.GetRequiredService<ICommandHandler<SuspendLicensesByCompanyCommand>>(),
            sp.GetRequiredService<ICommandHandler<ReactivateLicensesByCompanyCommand>>(),
            sp.GetRequiredService<IUnitOfWork>(),
            NullLogger<CompanyDelinquencyEventConsumer>.Instance);

    private async Task<string> GetCompanyStatusAsync(Guid companyId)
    {
        await using var admin = await OpenAdminConnectionAsync();
        return await admin.ExecuteScalarAsync<string>("""
            SELECT CASE status::int WHEN 1 THEN 'Active' WHEN 2 THEN 'Suspended' ELSE 'Deactivated' END
            FROM cmp_companies.companies WHERE id = @id
            """, new { id = companyId }) ?? string.Empty;
    }

    private async Task<string> GetLicenseStatusAsync(Guid licenseId)
    {
        await using var admin = await OpenAdminConnectionAsync();
        return await admin.ExecuteScalarAsync<string>(
            "SELECT status FROM cmp_licenses.licenses WHERE id = @id", new { id = licenseId }) ?? string.Empty;
    }

    private async Task<IReadOnlyList<string>> GetOutboxEventTypesAsync(Guid companyId)
    {
        await using var admin = await OpenAdminConnectionAsync();
        return (await admin.QueryAsync<string>(
            "SELECT event_type FROM cmp_events.outbox_messages WHERE company_id = @companyId",
            new { companyId })).ToList();
    }

    private async Task<long> CountOutboxEventsAsync(Guid companyId, string eventType)
    {
        await using var admin = await OpenAdminConnectionAsync();
        return await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_events.outbox_messages WHERE company_id = @companyId AND event_type = @eventType",
            new { companyId, eventType });
    }

    private async Task<long> CountOutboxPrefixAsync(Guid companyId, string prefix)
    {
        await using var admin = await OpenAdminConnectionAsync();
        return await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_events.outbox_messages WHERE company_id = @companyId AND event_type LIKE @prefix",
            new { companyId, prefix = prefix + "%" });
    }

    private async Task<(Guid Invoice1, Guid Invoice2, Guid LicenseId)> CreateSuspendedScenarioAsync(
        bool expiredCoverage)
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId, productId);
        var coverageStart = expiredCoverage ? DateTimeOffset.UtcNow.AddMonths(-2) : DateTimeOffset.UtcNow.AddMonths(-1);
        var coverageEnd = expiredCoverage ? DateTimeOffset.UtcNow.AddMonths(-1) : DateTimeOffset.UtcNow.AddMonths(1);
        var issuedAt = DateTimeOffset.UtcNow.AddDays(-5);
        var dueAt = DateTimeOffset.UtcNow.AddDays(-1);

        var first = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-DEL-1", issuedAt, dueAt, coverageStart, coverageEnd);
        var second = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-DEL-2", issuedAt, dueAt, coverageStart, coverageEnd);

        await RunHourlyAsync();
        await ProcessOutboxAsync();

        (await GetCompanyStatusAsync(companyId)).ShouldBe("Suspended");
        return (first, second, licenseId);
    }

    // ================================================================
    // I1: ciclo registro → pago → activación de licencia (InvoicePaid).
    // ================================================================
    [Fact]
    public async Task I1InvoicePaymentActivatesLicenseAndPersistsEvents()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var invoiceId = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I1",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));

        await MarkInvoicePaidAsync(companyId, invoiceId);
        await ProcessOutboxAsync();

        await using var admin = await OpenAdminConnectionAsync();
        var licenseCount = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_licenses.licenses WHERE company_id = @companyId AND status = 'Active'",
            new { companyId });
        licenseCount.ShouldBe(1);
        var eventTypes = await GetOutboxEventTypesAsync(companyId);
        eventTypes.ShouldContain("InvoicePaid");
        eventTypes.ShouldContain("LicenseActivated");
    }

    // ================================================================
    // I2: registro de factura por Company Administrator → 403.
    // ================================================================
    [Fact]
    public async Task I2CompanyAdminCannotRegisterInvoice()
    {
        var companyId = await SeedCompanyAsync();
        AuthenticateAs(role: "company-admin", companyId: companyId);

        var response = await _client.PostAsJsonAsync("/api/v1/billing-documents", new
        {
            companyId,
            externalDocumentRef = "FAC-I2",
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

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ================================================================
    // I3: anulación de factura pagada con hueco → LicenseSuspended inmediato.
    // ================================================================
    [Fact]
    public async Task I3VoidPaidInvoiceWithGapSuspendsLicense()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId, productId);
        var invoiceId = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I3",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await MarkInvoicePaidAsync(companyId, invoiceId);
        await VoidInvoiceAsync(companyId, invoiceId, specialConfirmation: true);

        await ProcessOutboxAsync();

        (await GetLicenseStatusAsync(licenseId)).ShouldBe("Suspended");
        (await GetOutboxEventTypesAsync(companyId)).ShouldContain("InvoiceVoidedCoverageGap");
        (await GetOutboxEventTypesAsync(companyId)).ShouldContain("LicenseSuspended");
    }

    // ================================================================
    // I4: anulación de factura pagada sin hueco → solo InvoiceVoided.
    // ================================================================
    [Fact]
    public async Task I4VoidPaidInvoiceWithoutGapKeepsLicense()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId, productId);
        var issuedAt = DateTimeOffset.UtcNow.AddDays(-5);
        var dueAt = DateTimeOffset.UtcNow.AddDays(-1);
        var coverageStart = DateTimeOffset.UtcNow.AddMonths(-1);
        var coverageEnd = DateTimeOffset.UtcNow.AddMonths(1);

        var first = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I4-A", issuedAt, dueAt, coverageStart, coverageEnd);
        var second = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I4-B", issuedAt, dueAt, coverageStart, coverageEnd);
        await MarkInvoicePaidAsync(companyId, first);
        await MarkInvoicePaidAsync(companyId, second);
        await VoidInvoiceAsync(companyId, first, specialConfirmation: true);

        await ProcessOutboxAsync();

        (await GetOutboxEventTypesAsync(companyId)).ShouldContain("InvoiceVoided");
        (await GetOutboxEventTypesAsync(companyId)).ShouldNotContain("InvoiceVoidedCoverageGap");
        (await GetLicenseStatusAsync(licenseId)).ShouldNotBe("Suspended");
    }

    // ================================================================
    // I5: anulación de factura pagada por CMP Admin Operational → 403.
    // ================================================================
    [Fact]
    public async Task I5OperationalAdminCannotVoidPaidInvoice()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var invoiceId = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I5",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await MarkInvoicePaidAsync(companyId, invoiceId);

        AuthenticateAs(role: "cmp-admin-operational", companyId: companyId);
        var response = await _client.PostAsJsonAsync($"/api/v1/billing-documents/{invoiceId}/void", new
        {
            reason = "corrección",
            specialAdministrativeConfirmation = true
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ================================================================
    // I6: 1 factura vencida → EnMora; empresa y licencia siguen Active.
    // ================================================================
    [Fact]
    public async Task I6SingleOverdueInvoiceKeepsAccessesAndLicense()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId, productId);
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I6",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));

        await RunHourlyAsync();

        (await GetCompanyStatusAsync(companyId)).ShouldBe("Active");
        (await GetLicenseStatusAsync(licenseId)).ShouldBe("Active");
        (await CountOutboxEventsAsync(companyId, "CompanyDelinquencyThresholdExceeded")).ShouldBe(0);
        (await CountOutboxEventsAsync(companyId, "CompanyDelinquencyTriggered")).ShouldBe(1);

        AuthenticateAs(role: "company-admin", companyId: companyId);
        var response = await _client.GetAsync($"/api/v1/companies/{companyId}/commercial-status");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("status").GetString().ShouldBe("EnMora");
        body.GetProperty("overdueUnpaidInvoices").GetInt32().ShouldBe(1);
    }

    // ================================================================
    // I7: 2 facturas vencidas → suspensión global de empresa y licencias.
    // ================================================================
    [Fact]
    public async Task I7SecondOverdueInvoiceSuspendsCompanyAndLicenses()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId, productId);
        var issuedAt = DateTimeOffset.UtcNow.AddDays(-5);
        var dueAt = DateTimeOffset.UtcNow.AddDays(-1);
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I7-A", issuedAt, dueAt,
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I7-B", issuedAt, dueAt,
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));

        await RunHourlyAsync();
        (await GetOutboxEventTypesAsync(companyId)).ShouldContain("CompanyDelinquencyThresholdExceeded");
        (await GetCompanyStatusAsync(companyId)).ShouldBe("Active");

        await ProcessOutboxAsync();

        (await GetCompanyStatusAsync(companyId)).ShouldBe("Suspended");
        (await GetLicenseStatusAsync(licenseId)).ShouldBe("Suspended");
        (await CountOutboxEventsAsync(companyId, "LicenseSuspended")).ShouldBeGreaterThanOrEqualTo(1);
    }

    // ================================================================
    // I8: pago que reduce de 2 a 1 vencidas → reactivación automática.
    // ================================================================
    [Fact]
    public async Task I8PaymentReducesToSingleOverdueAndReactivatesCompany()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var licenseId = await SeedLicenseAsync(companyId, subscriptionId, productId);
        var issuedAt = DateTimeOffset.UtcNow.AddDays(-5);
        var dueAt = DateTimeOffset.UtcNow.AddDays(-1);
        var first = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I8-A", issuedAt, dueAt,
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I8-B", issuedAt, dueAt,
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await RunHourlyAsync();
        await ProcessOutboxAsync();
        (await GetCompanyStatusAsync(companyId)).ShouldBe("Suspended");

        await MarkInvoicePaidAsync(companyId, first);
        await RunHourlyAsync();
        (await GetOutboxEventTypesAsync(companyId)).ShouldContain("CompanyDelinquencyRegularized");

        await ProcessOutboxAsync();

        (await GetCompanyStatusAsync(companyId)).ShouldBe("Active");
        (await GetOutboxEventTypesAsync(companyId)).ShouldContain("CompanyDelinquencyResolved");
        (await GetLicenseStatusAsync(licenseId)).ShouldBe("Active");
    }

    // ================================================================
    // I9: reactivación con cobertura pagada vigente → licencia Active.
    // ================================================================
    [Fact]
    public async Task I9ReactivationRestoresLicenseWithActiveCoverage()
    {
        var scenario = await CreateSuspendedScenarioAsync(expiredCoverage: false);

        await MarkInvoicePaidAsync(
            await GetCompanyIdForLicenseAsync(scenario.LicenseId), scenario.Invoice1);
        await RunHourlyAsync();
        await ProcessOutboxAsync();

        (await GetLicenseStatusAsync(scenario.LicenseId)).ShouldBe("Active");
    }

    // ================================================================
    // I10: reactivación con cobertura vencida → no se reactiva ni extiende.
    // ================================================================
    [Fact]
    public async Task I10ReactivationDoesNotReviveExpiredCoverage()
    {
        var scenario = await CreateSuspendedScenarioAsync(expiredCoverage: true);

        await MarkInvoicePaidAsync(
            await GetCompanyIdForLicenseAsync(scenario.LicenseId), scenario.Invoice1);
        await RunHourlyAsync();
        await ProcessOutboxAsync();

        (await GetLicenseStatusAsync(scenario.LicenseId)).ShouldBe("Suspended");
    }

    private async Task<Guid> GetCompanyIdForLicenseAsync(Guid licenseId)
    {
        await using var admin = await OpenAdminConnectionAsync();
        return await admin.ExecuteScalarAsync<Guid>(
            "SELECT company_id FROM cmp_licenses.licenses WHERE id = @id", new { id = licenseId });
    }

    // ================================================================
    // I11: reactivación idempotente sobre empresa ya Active → no-op.
    // ================================================================
    [Fact]
    public async Task I11ReactivationIsIdempotentForActiveCompany()
    {
        var companyId = await SeedCompanyAsync();
        using var scope = _factory!.Services.CreateScope();
        var consumer = CreateCompanyDelinquencyConsumer(scope.ServiceProvider);
        var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        accessor.SetContext(new TenantContext(null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
        var envelope = new IntegrationEventEnvelope(
            Guid.CreateVersion7(), "CompanyDelinquencyRegularized", DateTimeOffset.UtcNow,
            companyId, null, "1", null, EventPriority.Normal, JsonDocument.Parse("{}"));
        try
        {
            await consumer.HandleAsync(envelope, CancellationToken.None);
            await consumer.HandleAsync(envelope, CancellationToken.None);
        }
        finally
        {
            accessor.SetContext(TenantContext.Empty);
        }

        (await GetCompanyStatusAsync(companyId)).ShouldBe("Active");
        (await CountOutboxPrefixAsync(companyId, "CompanyReactivated")).ShouldBe(0);
    }

    // ================================================================
    // I12: re-ejecución del job de mora no duplica eventos ni fotografías.
    // ================================================================
    [Fact]
    public async Task I12HourlyJobIsIdempotent()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I12-A",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I12-B",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));

        await RunHourlyAsync();
        await RunHourlyAsync();

        (await CountOutboxEventsAsync(companyId, "CompanyDelinquencyThresholdExceeded")).ShouldBe(1);
        (await CountOutboxEventsAsync(companyId, "CompanyDelinquencyTriggered")).ShouldBe(1);
        await using var admin = await OpenAdminConnectionAsync();
        var evaluations = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_billing.commercial_status_evaluations WHERE company_id = @companyId",
            new { companyId });
        evaluations.ShouldBe(1);
    }

    // ================================================================
    // I13/I16: Company Administrator ajeno consulta estado comercial → 404.
    // ================================================================
    [Fact]
    public async Task I13CrossTenantCommercialStatusReturns404()
    {
        var companyA = await SeedCompanyAsync();
        var companyB = await SeedCompanyAsync();
        AuthenticateAs(role: "company-admin", companyId: companyB);

        var response = await _client.GetAsync($"/api/v1/companies/{companyA}/commercial-status");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task I16ForeignCompanyAdministratorGets404ForCommercialStatus()
    {
        var companyA = await SeedCompanyAsync();
        var companyB = await SeedCompanyAsync();
        AuthenticateAs(role: "company-admin", companyId: companyA);

        var response = await _client.GetAsync($"/api/v1/companies/{companyB}/commercial-status");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ================================================================
    // I14: InvoiceRegistered/InvoicePaid/InvoiceVoided persisten en Outbox.
    // ================================================================
    [Fact]
    public async Task I14InvoiceEventsArePersistedInOutbox()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        var paidInvoice = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I14-PAID",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await MarkInvoicePaidAsync(companyId, paidInvoice);
        var voidedInvoice = await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I14-VOID",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));
        await VoidInvoiceAsync(companyId, voidedInvoice);

        var eventTypes = await GetOutboxEventTypesAsync(companyId);
        eventTypes.ShouldContain("InvoiceRegistered");
        eventTypes.ShouldContain("InvoicePaid");
        eventTypes.ShouldContain("InvoiceVoided");
    }

    // ================================================================
    // I15: webhook CompanyDelinquencyTriggered con firma HMAC-SHA256 válida.
    // ================================================================
    [Fact]
    public async Task I15DelinquencyTriggeredWebhookHasValidSignature()
    {
        var companyId = await SeedCompanyAsync();
        var (subscriptionId, productId) = await SeedSubscriptionAsync(companyId);
        await RegisterInvoiceAsync(
            companyId, subscriptionId, productId, "FAC-I15",
            DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddMonths(-1), DateTimeOffset.UtcNow.AddMonths(1));

        var received = new List<(string Signature, string EventId, string Body, string Timestamp, string SchemaVersion)>();
        using var receiver = BuildReceiver(context =>
        {
            var body = new StreamReader(context.Request.Body).ReadToEndAsync().GetAwaiter().GetResult();
            received.Add((
                context.Request.Headers["X-CMP-Signature"].ToString(),
                context.Request.Headers["X-CMP-Event-Id"].ToString(),
                body,
                context.Request.Headers["X-CMP-Timestamp"].ToString(),
                context.Request.Headers["X-CMP-Schema-Version"].ToString()));
            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });

        var secret = "delinquency-webhook-secret-0123456789";
        using (var scope = _factory!.Services.CreateScope())
        {
            var api = scope.ServiceProvider.GetRequiredService<IEventsApi>();
            var reveal = await api.CreateSubscriptionAsync(new CreateWebhookSubscriptionRequest(
                productId, receiver.Url, ["CompanyDelinquencyTriggered"]));
            var resolver = (InMemorySigningSecretResolver)_factory.Services
                .GetRequiredService<ISigningSecretResolver>();
            await resolver.StoreAsync(reveal.SigningSecretKeyId, Encoding.UTF8.GetBytes(secret));
        }

        await RunHourlyAsync();
        await ProcessOutboxAsync();
        using (var scope = _factory!.Services.CreateScope())
        {
            var deliveryJob = scope.ServiceProvider.GetRequiredService<WebhookDeliveryJob>();
            await deliveryJob.RunAsync(50, CancellationToken.None);
        }

        received.ShouldHaveSingleItem();
        var item = received[0];
        WebhookSignatureCalculator.Verify(
            long.Parse(item.Timestamp, System.Globalization.CultureInfo.InvariantCulture),
            Guid.Parse(item.EventId),
            item.SchemaVersion,
            item.Body,
            Encoding.UTF8.GetBytes(secret),
            item.Signature).ShouldBeTrue();
    }

    private static FakeWebhookReceiver BuildReceiver(Func<HttpContext, Task> handler)
    {
        var receiver = new FakeWebhookReceiver(handler);
        receiver.Start();
        return receiver;
    }

    private sealed class FakeWebhookReceiver : IDisposable
    {
        private readonly WebApplication _app;
        private readonly CancellationTokenSource _cts = new();

        public FakeWebhookReceiver(Func<HttpContext, Task> handler)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.MapPost("/hook", async context => await handler(context));
        }

        public string Url { get; private set; } = string.Empty;

        public void Start()
        {
            _app.StartAsync(_cts.Token).GetAwaiter().GetResult();
            Url = _app.Urls.First().Replace("0.0.0.0", "127.0.0.1") + "/hook";
        }

        public void Dispose()
        {
            _app.StopAsync(_cts.Token).GetAwaiter().GetResult();
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _cts.Dispose();
        }
    }
}
