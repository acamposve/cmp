using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cmp.Modules.Integrations.Application;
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
/// Pruebas de integración W3-T7 (Doc 09 §5, matriz I12–I15, I18, I19): Sync Digest
/// M2M sobre PostgreSQL real, alcance por producto, ETag/304, detección de drift y
/// gobernanza RFC 9457 con X-Correlation-Id.
/// </summary>
public sealed class SyncDigestIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";
    private const string DigestCapability = "integrations.sync-digest.read";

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

        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Products", "0001_create_products.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Companies", "0001_create_companies.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Subscriptions", "0001_create_subscriptions.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Licenses", "0001_create_licenses.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Authorization", "0001_create_authorization.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit", "0001_create_audit.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events", "0001_create_events.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Integrations", "0001_create_integrations.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Integrations", "0002_sync_digest_states.sql")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_products, cmp_companies, cmp_subscriptions, cmp_licenses,
                cmp_authorization, cmp_audit, cmp_events, cmp_integrations TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_products TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_companies TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_subscriptions TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_licenses TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_authorization TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_integrations TO {AppRole};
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

    private void AuthenticateAsPlatformAdmin()
    {
        using var scope = _factory!.Services.CreateScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Identity.Application.IJwtTokenService>();
        var token = tokenService.IssueContextualToken(new Cmp.Modules.Identity.Application.ContextualTokenRequest(
            Guid.CreateVersion7(), null, null, "CMP Admin Full", ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
    }

    private async Task<Guid> CreateProductAsync()
    {
        AuthenticateAsPlatformAdmin();
        var response = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code = $"producto-{Guid.NewGuid():N}"[..16],
            name = "Producto Sync Digest",
            description = "Producto de prueba para Sync Digest",
            requiresMfaByDefault = false
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task ApproveDigestCapabilityAsync(Guid productId)
    {
        using var scope = _factory!.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<M2mCredentialService>();
        var result = await service.ApproveCapabilityAsync(
            new ApproveProductCapabilityCommand(productId, DigestCapability, Guid.CreateVersion7()));
        result.IsSuccess.ShouldBeTrue();
    }

    private async Task<(string ClientId, string Secret)> CreateCredentialAsync(Guid productId)
    {
        AuthenticateAsPlatformAdmin();
        var response = await _client.PostAsJsonAsync("/api/v1/integrations/credentials", new
        {
            productId,
            expiresAt = (DateTimeOffset?)null
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("clientId").GetString()!, body.GetProperty("secret").GetString()!);
    }

    private async Task<string> GetM2mTokenAsync(string clientId, string secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        var response = await _client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private async Task<Guid> SeedCompanyAsync()
    {
        var companyId = Guid.CreateVersion7();
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_companies.companies
                (id, company_id, tax_identification, legal_name, trade_name, country,
                 address, phone, contact_email, status, registered_at)
            VALUES
                (@id, @id, @tax, @legal, @legal, 'UY', 'Calle 123',
                 '+59899111222', 'contacto@empresa.uy', 1, now())
            """, new
        {
            id = companyId,
            tax = $"2{Guid.NewGuid():N}"[..12],
            legal = $"Empresa {Guid.NewGuid():N}"[..20],
        });
        return companyId;
    }

    private async Task<(Guid SubscriptionId, Guid LicenseId)> SeedSubscriptionAndLicenseAsync(
        Guid companyId, Guid productId, string licenseStatus = "Active")
    {
        var subscriptionId = Guid.CreateVersion7();
        var licenseId = Guid.CreateVersion7();
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("""
            INSERT INTO cmp_subscriptions.subscriptions
                (id, company_id, product_id, billing_cycle, start_date, current_period_end,
                 user_quota_limit, contracted_module_ids, contracted_capability_keys, status, created_at)
            VALUES
                (@id, @companyId, @productId, 'Monthly', now() - interval '1 month',
                 now() + interval '1 month', 25, '[]'::jsonb, '[]'::jsonb, 'Active', now())
            """, new { id = subscriptionId, companyId, productId });

        await admin.ExecuteAsync("""
            INSERT INTO cmp_licenses.licenses
                (id, company_id, subscription_id, product_id, status, issued_at)
            VALUES
                (@id, @companyId, @subscriptionId, @productId, @status, now() - interval '1 month')
            """, new { id = licenseId, companyId, subscriptionId, productId, status = licenseStatus });

        return (subscriptionId, licenseId);
    }

    private async Task<HttpResponseMessage> RequestDigestAsync(
        string m2mToken,
        Guid companyId,
        Guid? productId,
        string? ifNoneMatch = null,
        Guid? correlationId = null,
        bool useBasicAuth = false,
        string? clientId = null,
        string? secret = null)
    {
        var query = productId is null ? string.Empty : $"?productId={productId.Value}";
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/companies/{companyId}/sync-digest{query}");
        request.Headers.Authorization = useBasicAuth
            ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")))
            : new AuthenticationHeaderValue("Bearer", m2mToken);
        if (!string.IsNullOrEmpty(ifNoneMatch))
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        }

        if (correlationId is { } id)
        {
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", id.ToString());
        }

        return await _client.SendAsync(request);
    }

    private async Task<(Guid CompanyId, Guid ProductId, string ClientId, string Secret, string Token)> SeedDigestScopeAsync()
    {
        var productId = await CreateProductAsync();
        await ApproveDigestCapabilityAsync(productId);
        var (clientId, secret) = await CreateCredentialAsync(productId);
        var companyId = await SeedCompanyAsync();
        await SeedSubscriptionAndLicenseAsync(companyId, productId);
        var token = await GetM2mTokenAsync(clientId, secret);
        return (companyId, productId, clientId, secret, token);
    }

    // I12 + I19 + U-servicio: 200 con ETag, 304 con ETag/If-None-Match y sin cuerpo.
    [Fact]
    public async Task I12AndI19DigestReturns304WhenIfNoneMatchMatches()
    {
        var (companyId, productId, _, _, token) = await SeedDigestScopeAsync();

        var first = await RequestDigestAsync(token, companyId, productId);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var payload = await first.Content.ReadFromJsonAsync<JsonElement>();
        var digest = payload.GetProperty("digest").GetString()!;
        payload.GetProperty("stateEpoch").GetInt64().ShouldBeGreaterThanOrEqualTo(1);
        payload.GetProperty("schemaVersion").GetInt32().ShouldBe(1);
        first.Headers.ETag.ShouldNotBeNull();
        first.Headers.ETag!.ToString().ShouldContain(digest);

        var notModified = await RequestDigestAsync(token, companyId, productId, first.Headers.ETag.ToString());
        notModified.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        (await notModified.Content.ReadAsStringAsync()).ShouldBeEmpty();

        // El contrato también acepta el digest citado directamente (Doc 09 §5.2).
        var quoted = await RequestDigestAsync(token, companyId, productId, $"\"{digest}\"");
        quoted.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    // I13: tras suspender la empresa (y sus licencias) el digest y stateEpoch cambian.
    [Fact]
    public async Task I13SuspendingCompanyChangesDigestAndEpoch()
    {
        var (companyId, productId, _, _, token) = await SeedDigestScopeAsync();

        var first = await RequestDigestAsync(token, companyId, productId);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var firstDigest = firstBody.GetProperty("digest").GetString()!;
        var firstEpoch = firstBody.GetProperty("stateEpoch").GetInt64();
        var firstEtag = first.Headers.ETag!.ToString();

        await using (var admin = await OpenAdminConnectionAsync())
        {
            await admin.ExecuteAsync(
                "UPDATE cmp_companies.companies SET status = 2, suspended_at = now() WHERE id = @companyId",
                new { companyId });
            await admin.ExecuteAsync(
                "UPDATE cmp_licenses.licenses SET status = 'Suspended', suspended_at = now() WHERE company_id = @companyId",
                new { companyId });
        }

        var second = await RequestDigestAsync(token, companyId, productId, firstEtag);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        secondBody.GetProperty("digest").GetString().ShouldNotBe(firstDigest);
        secondBody.GetProperty("stateEpoch").GetInt64().ShouldBeGreaterThan(firstEpoch);
        second.Headers.ETag!.ToString().ShouldNotBe(firstEtag);
    }

    // I14: empresa fuera del alcance del producto (sin licencias) → 404.
    [Fact]
    public async Task I14CompanyOutsideProductScopeReturns404()
    {
        var productId = await CreateProductAsync();
        await ApproveDigestCapabilityAsync(productId);
        var (clientId, secret) = await CreateCredentialAsync(productId);
        var token = await GetM2mTokenAsync(clientId, secret);
        var companyId = await SeedCompanyAsync();

        var response = await RequestDigestAsync(token, companyId, productId);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("integrations.company_not_in_scope");
    }

    // I15: una credencial solo consulta el digest de su propio producto → 403.
    [Fact]
    public async Task I15CredentialCannotReadAnotherProductDigest()
    {
        var productA = await CreateProductAsync();
        await ApproveDigestCapabilityAsync(productA);
        var (clientId, secret) = await CreateCredentialAsync(productA);
        var token = await GetM2mTokenAsync(clientId, secret);
        var companyId = await SeedCompanyAsync();
        await SeedSubscriptionAndLicenseAsync(companyId, productA);
        var productB = await CreateProductAsync();

        var response = await RequestDigestAsync(token, companyId, productB);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("integrations.product_mismatch");
    }

    // I18: error de dominio y gobernanza RFC 9457 con correlationId propagado.
    [Fact]
    public async Task I18DomainErrorUsesProblemDetailsWithCorrelationId()
    {
        var scope = await SeedDigestScopeAsync();
        var correlationId = Guid.CreateVersion7();

        var response = await RequestDigestAsync(
            scope.Token, scope.CompanyId, productId: null, correlationId: correlationId);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.GetValues("X-Correlation-Id").ShouldContain(correlationId.ToString());
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        var problem = document.RootElement;
        problem.GetProperty("code").GetString().ShouldBe("integrations.product_required");
        problem.GetProperty("correlationId").GetString().ShouldBe(correlationId.ToString());
        raw.ShouldNotContain("StackTrace");
        raw.ShouldNotContain("Exception");
    }

    // I7/W3-T7: falta la capacidad aprobada → 403 capability_not_approved.
    [Fact]
    public async Task M2mWithoutDigestCapabilityReturnsCapabilityNotApproved()
    {
        var productId = await CreateProductAsync();
        var (clientId, secret) = await CreateCredentialAsync(productId);
        var token = await GetM2mTokenAsync(clientId, secret);
        var companyId = await SeedCompanyAsync();
        await SeedSubscriptionAndLicenseAsync(companyId, productId);

        var response = await RequestDigestAsync(token, companyId, productId);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("capability_not_approved");
    }

    // El digest también acepta Basic directo (Modo 2) y rechaza un JWT de usuario.
    [Fact]
    public async Task DigestAcceptsBasicM2mAndRejectsUserJwt()
    {
        var (companyId, productId, clientId, secret, token) = await SeedDigestScopeAsync();

        var basic = await RequestDigestAsync(
            token, companyId, productId, useBasicAuth: true, clientId: clientId, secret: secret);
        basic.StatusCode.ShouldBe(HttpStatusCode.OK, await basic.Content.ReadAsStringAsync());

        AuthenticateAsPlatformAdmin();
        var jwt = await _client.GetAsync(
            $"/api/v1/companies/{companyId}/sync-digest?productId={productId}");
        jwt.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
