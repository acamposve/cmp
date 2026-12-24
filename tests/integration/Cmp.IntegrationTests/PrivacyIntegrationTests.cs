using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración W4-T1 (Doc 13 §2–5, matriz I5–I7, I14, I17, I22): PostgreSQL
/// 17 real (Testcontainers) con la política RLS dual de cmp_privacy, autoservicio del
/// titular, aislamiento por empresa y flujo de solicitudes ARCO/GDPR.
/// </summary>
public sealed class PrivacyIntegrationTests : IAsyncLifetime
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

        // Migraciones: Identity + Companies + Authorization + Subscriptions + Products
        // (registro/login de titulares con membresía: sin ella el usuario sería
        // platform admin y el login exigiría MFA fuerte, Doc 04 §6.4), auditoría
        // (puerto IAuditRecorder) y Privacy.
        foreach (var (module, file) in new[]
        {
            ("Identity", "0001_create_identity.sql"),
            ("Companies", "0001_create_companies.sql"),
            ("Authorization", "0001_create_authorization.sql"),
            ("Subscriptions", "0001_create_subscriptions.sql"),
            ("Products", "0001_create_products.sql"),
            ("Audit", "0001_create_audit.sql"),
            ("Privacy", "0001_create_privacy.sql"),
        })
        {
            await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration(module, file)));
        }

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_identity, cmp_companies, cmp_authorization, cmp_subscriptions, cmp_products, cmp_audit, cmp_privacy TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_identity TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_companies TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_authorization TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_subscriptions TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_products TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_privacy TO {AppRole};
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

    // I7: apertura de solicitud por autoservicio → 201 con RequestId y DueAt.
    [Fact]
    public async Task SubmitRequestSelfServiceReturns201WithDueAt()
    {
        var token = await RegisterLoginAndSelectContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await _client.PostAsJsonAsync("/api/v1/privacy/requests",
            new { requestType = "Access" });

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("requestId").GetGuid().ShouldNotBe(Guid.Empty);
        body.GetProperty("status").GetString().ShouldBe("Submitted");
        body.GetProperty("dueAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow);
    }

    // I6/I7: revocación de autoservicio con evidencia histórica conservada.
    [Fact]
    public async Task ConsentRevokeKeepsGrantRecordAndHistory()
    {
        var token = await RegisterLoginAndSelectContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var grant = await _client.PostAsJsonAsync("/api/v1/privacy/consents",
            new { purpose = "terms.v1", legalBasis = "Consent", textVersion = "terms@2026-01-15" });
        grant.StatusCode.ShouldBe(HttpStatusCode.Created, await grant.Content.ReadAsStringAsync());
        var granted = await grant.Content.ReadFromJsonAsync<JsonElement>();
        var consentId = granted.GetProperty("consentId").GetGuid();

        var revoke = await _client.PostAsJsonAsync($"/api/v1/privacy/consents/{consentId}/revoke",
            new { reasonCode = "user.requested" });
        revoke.StatusCode.ShouldBe(HttpStatusCode.OK, await revoke.Content.ReadAsStringAsync());

        var revoked = await revoke.Content.ReadFromJsonAsync<JsonElement>();
        revoked.GetProperty("status").GetString().ShouldBe("Revoked");
        revoked.GetProperty("grantedAt").GetDateTimeOffset().ShouldBe(
            granted.GetProperty("grantedAt").GetDateTimeOffset()); // otorgamiento intacto

        // El historial conserva AMBAS transiciones (append-only).
        var history = await _client.GetAsync($"/api/v1/privacy/consents/{consentId}/history");
        history.StatusCode.ShouldBe(HttpStatusCode.OK);
        var transitions = await history.Content.ReadFromJsonAsync<JsonElement>();
        transitions.GetArrayLength().ShouldBe(2);
        transitions[0].GetProperty("toStatus").GetString().ShouldBe("Granted");
        transitions[1].GetProperty("toStatus").GetString().ShouldBe("Revoked");
    }

    // I22: un usuario sin rol CMP Admin Full no ejecuta Crypto-Shredding.
    [Fact]
    public async Task ApproveErasureRequiresPlatformAdmin()
    {
        var token = await RegisterLoginAndSelectContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var created = await _client.PostAsJsonAsync("/api/v1/privacy/requests",
            new { requestType = "Erasure" });
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var requestId = body.GetProperty("requestId").GetGuid();

        var response = await _client.PostAsync($"/api/v1/privacy/requests/{requestId}/approve-erasure", null);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("Privacy.Request.OnlyPrivacyAdmin");
    }

    // I17: rechazo con motivo obligatorio (400 sin motivo).
    [Fact]
    public async Task RejectWithoutNotesReturns400()
    {
        var token = await RegisterLoginAndSelectContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var created = await _client.PostAsJsonAsync("/api/v1/privacy/requests",
            new { requestType = "Access" });
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var requestId = body.GetProperty("requestId").GetGuid();

        var response = await _client.PostAsJsonAsync($"/api/v1/privacy/requests/{requestId}/reject",
            new { resolutionNotes = "   " });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("Privacy.Notes.Required");
    }

    // RLS: el titular ve solo sus propias solicitudes (I14).
    [Fact]
    public async Task DataSubjectSeesOnlyOwnRequests()
    {
        var tokenA = await RegisterLoginAndSelectContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        await _client.PostAsJsonAsync("/api/v1/privacy/requests", new { requestType = "Access" });

        var tokenB = await RegisterLoginAndSelectContextAsync();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
        var listB = await _client.GetAsync("/api/v1/privacy/requests");
        listB.StatusCode.ShouldBe(HttpStatusCode.OK);
        var requests = await listB.Content.ReadFromJsonAsync<JsonElement>();
        requests.GetArrayLength().ShouldBe(0); // RLS: no ve las de A
    }

    /// <summary>
    /// Registra empresa + usuario + invitación + login + select-context (mismo
    /// flujo que Wave1CoreIntegrationTests): sin membresía el usuario sería
    /// platform admin y el login exigiría MFA fuerte (Doc 04 §6.4).
    /// </summary>
    private async Task<string> RegisterLoginAndSelectContextAsync()
    {
        var email = $"privacy-{Guid.CreateVersion7():N}@example.com";
        var password = "Password123!";
        var companyName = "Empresa Privacy " + Guid.CreateVersion7().ToString("N")[..6];

        // El flujo de alta es anónimo: si quedara el Bearer de un titular previo,
        // la invitación se evaluaría en SU empresa (RLS) y no vería la suscripción
        // de la nueva → cupo 0 (user_quota_exceeded).
        // W4-T7b: el alta de empresa e invitación inicial la ejecuta un CMP Admin
        // (token de plataforma, Doc 03 §5.1); jamás es anónima.
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestTokens.PlatformAdmin(_factory!.Services));

        // 1. Registro de empresa (CMP Admin, Doc 03 §5.1).
        var companyResponse = await _client.PostAsJsonAsync("/api/v1/companies", new
        {
            taxIdentification = $"21{Guid.CreateVersion7().ToString("N")[..11]}",
            legalName = companyName,
            tradeName = companyName,
            country = "UY",
            street = "Av. Principal 123",
            postalCode = "11000",
            city = "Montevideo",
            addressCountry = "UY",
            phone = "+598 2 000 0000",
            contactEmail = email
        });
        companyResponse.StatusCode.ShouldBe(HttpStatusCode.Created,
            await companyResponse.Content.ReadAsStringAsync());
        var companyBody = await companyResponse.Content.ReadFromJsonAsync<JsonElement>();
        var companyId = companyBody.GetProperty("id").GetGuid();

        await SeedUnlimitedSubscriptionAsync(companyId);

        // 2. Registro de usuario global.
        var register = await _client.PostAsJsonAsync("/api/v1/users", new
        {
            email,
            displayName = "Titular de Prueba",
            password,
        });
        register.StatusCode.ShouldBe(HttpStatusCode.Created,
            await register.Content.ReadAsStringAsync());

        // 3. Invitación + aceptación (crea la membresía Active).
        var invitation = await _client.PostAsJsonAsync("/api/v1/invitations", new
        {
            companyId,
            email,
            role = "Company Administrator"
        });
        invitation.StatusCode.ShouldBe(HttpStatusCode.Created,
            await invitation.Content.ReadAsStringAsync());
        var invitationBody = await invitation.Content.ReadFromJsonAsync<JsonElement>();
        var invitationToken = invitationBody.GetProperty("invitationToken").GetString()!;

        var accepted = await _client.PostAsJsonAsync("/api/v1/invitations/accept", new
        {
            token = invitationToken,
            password,
            displayName = "Titular de Prueba"
        });
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK,
            await accepted.Content.ReadAsStringAsync());

        // 4. Login + selección de contexto → access token contextual ES256.
        _client.DefaultRequestHeaders.Authorization = null;
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = email, password });
        login.StatusCode.ShouldBe(HttpStatusCode.OK,
            await login.Content.ReadAsStringAsync());
        var loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        loginBody.GetProperty("mfaRequired").GetBoolean().ShouldBeFalse();
        var sessionId = loginBody.GetProperty("sessionId").GetGuid();

        // select-context exige el Bearer global del propio titular (W4-T7b).
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", loginBody.GetProperty("accessToken").GetString());
        var selectRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/select-context")
        {
            Content = JsonContent.Create(new { sessionId, companyId })
        };
        selectRequest.Headers.Add("X-Requested-With", "CMP-SPA");
        var select = await _client.SendAsync(selectRequest);
        select.StatusCode.ShouldBe(HttpStatusCode.OK,
            await select.Content.ReadAsStringAsync());
        var selectBody = await select.Content.ReadFromJsonAsync<JsonElement>();
        return selectBody.GetProperty("accessToken").GetString()!;
    }

    /// <summary>Suscripción con cupo amplio (Doc 07 §6.1), igual que Wave1.</summary>
    private async Task SeedUnlimitedSubscriptionAsync(Guid companyId)
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync("""
            INSERT INTO cmp_products.product_capabilities
                (id, product_id, capability_key, name, approval_status)
            VALUES
                (@id, @platformProductId, 'licenses.core.activate', 'Activación de licencias', 'Approved')
            ON CONFLICT (capability_key) DO NOTHING
            """, new
        {
            id = Guid.CreateVersion7(),
            platformProductId = Guid.Empty
        });

        await admin.ExecuteAsync("""
            INSERT INTO cmp_subscriptions.subscriptions
                (id, company_id, product_id, billing_cycle, start_date, current_period_end,
                 user_quota_limit, contracted_module_ids, contracted_capability_keys, status)
            VALUES
                (@id, @companyId, @productId, 'Monthly', now(), now() + interval '1 year',
                 100, '[]'::jsonb, @capabilities::jsonb, 'Active')
            """, new
        {
            id = Guid.CreateVersion7(),
            companyId,
            productId = Guid.CreateVersion7(),
            capabilities = """["licenses.core.activate", "companies.core.read", "authorization.roles.manage"]"""
        });
    }

    private static string FindMigration(string module, string fileName)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "src", "modules", module,
                $"Cmp.Modules.{module}.Infrastructure", "Migrations", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new InvalidOperationException($"Migración no encontrada: {module}/{fileName}");
    }
}
