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

        // Migraciones mínimas: auditoría (puerto IAuditRecorder) y Privacy.
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit", "0001_create_audit.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Privacy", "0001_create_privacy.sql")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_audit, cmp_privacy TO {AppRole};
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

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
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
        grant.StatusCode.ShouldBe(HttpStatusCode.Created);
        var granted = await grant.Content.ReadFromJsonAsync<JsonElement>();
        var consentId = granted.GetProperty("consentId").GetGuid();

        var revoke = await _client.PostAsJsonAsync($"/api/v1/privacy/consents/{consentId}/revoke",
            new { reasonCode = "user.requested" });
        revoke.StatusCode.ShouldBe(HttpStatusCode.OK);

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
    /// Registra usuario global + login + select-context (sin empresa: contexto de
    /// plataforma personal) y devuelve el access token contextual.
    /// </summary>
    private async Task<string> RegisterLoginAndSelectContextAsync()
    {
        var email = $"privacy-{Guid.CreateVersion7():N}@example.com";
        var password = "Password123!";

        var register = await _client.PostAsJsonAsync("/api/v1/users", new
        {
            email,
            displayName = "Titular de Prueba",
            password,
        });
        register.StatusCode.ShouldBe(HttpStatusCode.Created,
            await register.Content.ReadAsStringAsync());

        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        login.StatusCode.ShouldBe(HttpStatusCode.OK,
            await login.Content.ReadAsStringAsync());
        var loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = loginBody.GetProperty("sessionId").GetGuid();

        // select-context exige CompanyId: sin membresía se usa el login directo,
        // que emite un token contextual sin empresa (contexto de plataforma personal).
        var select = await _client.PostAsJsonAsync("/api/v1/auth/select-context",
            new { sessionId, companyId = Guid.Empty });
        select.StatusCode.ShouldBe(HttpStatusCode.OK,
            await select.Content.ReadAsStringAsync());
        var selectBody = await select.Content.ReadFromJsonAsync<JsonElement>();
        return selectBody.GetProperty("accessToken").GetString()!;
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
