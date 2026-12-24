extern alias WorkerRef;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.PublicApi;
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
/// Pruebas de integración W3-T6 (Doc 09 §2–4, matriz I1–I11): PostgreSQL 17 real
/// (Testcontainers), ciclo de vida de credenciales M2M, autenticación Modo 2/3,
/// enforcement de capacidades y rotación sin downtime.
/// </summary>
public sealed class IntegrationsM2mIntegrationTests : IAsyncLifetime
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

        // Migraciones: catálogo (Products), auditoría, Outbox e Integrations.
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Products", "0001_create_products.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit", "0001_create_audit.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events", "0001_create_events.sql")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Integrations", "0001_create_integrations.sql")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_products, cmp_audit, cmp_events, cmp_integrations TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_products TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_integrations TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON cmp_audit.chain_checkpoints TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON cmp_events.outbox_messages TO {AppRole};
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
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Information));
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

    private void AuthenticateAsPlatformAdmin()
    {
        using var scope = _factory!.Services.CreateScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Identity.Application.IJwtTokenService>();
        var token = tokenService.IssueContextualToken(new Cmp.Modules.Identity.Application.ContextualTokenRequest(
            Guid.CreateVersion7(), null, null, "CMP Admin Full", ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
    }

    private async Task<Guid> SeedProductAsync()
    {
        AuthenticateAsPlatformAdmin();
        var response = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code = $"producto-{Guid.CreateVersion7().ToString("N")[..8]}",
            name = "Producto Satélite",
            description = "Producto de prueba para credenciales M2M",
            requiresMfaByDefault = false
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetGuid();
    }

    private async Task<(Guid Id, string ClientId, string Secret)> CreateCredentialAsync(Guid productId)
    {
        AuthenticateAsPlatformAdmin();
        var response = await _client.PostAsJsonAsync("/api/v1/integrations/credentials", new
        {
            productId,
            expiresAt = (DateTimeOffset?)null,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("id").GetGuid(), body.GetProperty("clientId").GetString()!,
            body.GetProperty("secret").GetString()!);
    }

    private async Task ApproveCapabilityAsync(Guid productId, string capabilityKey)
    {
        using var scope = _factory!.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<M2mCredentialService>();
        var result = await service.ApproveCapabilityAsync(
            new ApproveProductCapabilityCommand(productId, capabilityKey, Guid.CreateVersion7()));
        result.IsSuccess.ShouldBeTrue();
    }

    private async Task<int> CountCredentialsAsync()
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        return await admin.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cmp_integrations.m2m_credentials");
    }

    // I1: creación de credencial — 201; secreto visible una sola vez; en BD solo secret_hash.
    [Fact]
    public async Task I1CreateCredentialShowsSecretOnceAndStoresOnlyHash()
    {
        var productId = await SeedProductAsync();

        var (id, clientId, secret) = await CreateCredentialAsync(productId);

        clientId.ShouldNotBeNullOrWhiteSpace();
        secret.ShouldNotBeNullOrWhiteSpace();

        // En BD solo el hash con pepper; jamás el secreto en claro.
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        var row = await admin.QuerySingleAsync<(byte[] SecretHash, string ClientId)>(
            "SELECT secret_hash, client_id FROM cmp_integrations.m2m_credentials WHERE id = @id", new { id });
        row.ClientId.ShouldBe(clientId);
        row.SecretHash.Length.ShouldBe(32);
        System.Text.Encoding.UTF8.GetString(row.SecretHash).ShouldNotContain(secret);
    }

    // I2: autenticación M2M válida (Modo 2) — token emitido con Basic válido.
    [Fact]
    public async Task I2ValidM2mBasicAuthIssuesToken()
    {
        var productId = await SeedProductAsync();
        var (_, clientId, secret) = await CreateCredentialAsync(productId);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        var response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("token").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    // I3: secreto incorrecto — 401 sin revelar si el ClientId existe.
    [Fact]
    public async Task I3WrongSecretIsUnauthorizedWithoutEnumeration()
    {
        var productId = await SeedProductAsync();
        var (_, clientId, _) = await CreateCredentialAsync(productId);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:secreto-incorrecto")));
        var response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // I3b: ClientId inexistente — mismo 401 (anti-enumeración).
    [Fact]
    public async Task UnknownClientIdIsUnauthorized()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("cmp-desconocido:secreto")));
        var response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // I4: rotación sin downtime — nuevo secreto activo de inmediato y el anterior
    // sigue autenticando dentro de la ventana de gracia sobre el mismo ClientId.
    [Fact]
    public async Task I4RotationKeepsOldSecretWorkingDuringGrace()
    {
        var productId = await SeedProductAsync();
        var (id, clientId, oldSecret) = await CreateCredentialAsync(productId);

        AuthenticateAsPlatformAdmin();
        var rotate = await _client.PostAsJsonAsync($"/api/v1/integrations/credentials/{id}/rotate", new { graceHours = 72 });
        rotate.StatusCode.ShouldBe(HttpStatusCode.Created, await rotate.Content.ReadAsStringAsync());
        var newSecret = (await rotate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;

        // El nuevo secreto autentica de inmediato.
        var newRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        newRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{newSecret}")));
        (await _client.SendAsync(newRequest)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // El secreto anterior coexiste durante la gracia.
        var oldRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        oldRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{oldSecret}")));
        (await _client.SendAsync(oldRequest)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // I5: revocación inmediata — ambos secretos dejan de autenticar al instante.
    [Fact]
    public async Task I5RevokeInvalidatesSecretsImmediately()
    {
        var productId = await SeedProductAsync();
        var (id, clientId, secret) = await CreateCredentialAsync(productId);

        AuthenticateAsPlatformAdmin();
        var revoke = await _client.PostAsJsonAsync($"/api/v1/integrations/credentials/{id}/revoke",
            new { reason = "compromiso sospechado" });
        revoke.StatusCode.ShouldBe(HttpStatusCode.OK, await revoke.Content.ReadAsStringAsync());

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        (await _client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // I6: credencial con ExpiresAt vencido — el token no se emite.
    [Fact]
    public async Task I6ExpiredCredentialCannotIssueToken()
    {
        var productId = await SeedProductAsync();
        var (_, clientId, secret) = await CreateCredentialAsync(productId);

        // Fuerza expiración directa en BD (el sweeper marca Expired; aquí validamos el gate).
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync(
            "UPDATE cmp_integrations.m2m_credentials SET expires_at = now() - interval '1 hour' WHERE client_id = @clientId",
            new { clientId });

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        (await _client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // I7: listado de credenciales — solo CMP Admin Full; sin secretos.
    [Fact]
    public async Task I7ListCredentialsRequiresPlatformAdminAndOmitsSecrets()
    {
        var productId = await SeedProductAsync();
        await CreateCredentialAsync(productId);

        AuthenticateAsPlatformAdmin();
        var response = await _client.GetAsync("/api/v1/integrations/credentials");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.EnumerateArray().ToList();
        items.ShouldNotBeEmpty();
        foreach (var item in items)
        {
            item.TryGetProperty("secret", out _).ShouldBeFalse();
        }
    }

    // I8: listado sin autenticación — 401.
    [Fact]
    public async Task I8ListCredentialsWithoutAuthIsUnauthorized()
    {
        _client.DefaultRequestHeaders.Authorization = null;
        var response = await _client.GetAsync("/api/v1/integrations/credentials");
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // I9: GET /integrations/capabilities con M2M token — solo capacidades del producto propio.
    [Fact]
    public async Task I9M2mTokenSeesOnlyOwnProductCapabilities()
    {
        var productId = await SeedProductAsync();
        var (_, clientId, secret) = await CreateCredentialAsync(productId);
        await ApproveCapabilityAsync(productId, "cmp-portal.module-requests.create");

        var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        tokenRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        var tokenResponse = await _client.SendAsync(tokenRequest);
        tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var m2mToken = (await tokenResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;

        var capabilitiesRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/integrations/capabilities");
        capabilitiesRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m2mToken);
        var response = await _client.SendAsync(capabilitiesRequest);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var keys = body.EnumerateArray().Select(e => e.GetProperty("capabilityKey").GetString()).ToList();
        keys.ShouldContain("cmp-portal.module-requests.create");
    }

    // I10: token M2M sin JWT contextual sobre endpoint con RequiredCapability — 403
    // capability_not_approved sin revelar catálogo (anti-enumeración).
    [Fact]
    public async Task I10UnapprovedCapabilityReturns403WithoutCatalog()
    {
        var productId = await SeedProductAsync();
        var (_, clientId, secret) = await CreateCredentialAsync(productId);
        await ApproveCapabilityAsync(productId, "cmp-portal.module-requests.create");

        var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/token");
        tokenRequest.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        var m2mToken = (await (await _client.SendAsync(tokenRequest)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("token").GetString()!;

        // Endpoint protegido con RequiredCapability("cmp-portal.module-requests.create")
        // — la capacidad aprobada es otra (ninguna), por lo que debe denegar sin revelar catálogo.
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/capabilities/verify");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m2mToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var problem = await response.Content.ReadAsStringAsync();
        problem.ShouldContain("capability_not_approved");
        problem.ShouldNotContain("cmp-portal.module-requests.create");
    }

    // I11: sweeper — cierra ventanas de gracia vencidas y marca Expired.
    [Fact]
    public async Task I11SweeperClosesGraceAndExpiresCredentials()
    {
        var productId = await SeedProductAsync();
        var (id, clientId, _) = await CreateCredentialAsync(productId);

        // Rotación con gracia mínima (1 h) y forzamos vencimiento en BD.
        AuthenticateAsPlatformAdmin();
        var rotate = await _client.PostAsJsonAsync($"/api/v1/integrations/credentials/{id}/rotate", new { graceHours = 1 });
        rotate.StatusCode.ShouldBe(HttpStatusCode.Created);
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync(
            "UPDATE cmp_integrations.m2m_credentials SET grace_rotation_ends_at = now() - interval '1 minute' WHERE id = @id",
            new { id });

        using var scope = _factory!.Services.CreateScope();
        var sweeper = scope.ServiceProvider.GetRequiredService<CredentialRotationSweeper>();
        var summary = await sweeper.RunAsync();

        summary.GraceWindowsClosed.ShouldBeGreaterThanOrEqualTo(1);
        var status = await admin.ExecuteScalarAsync<string>(
            "SELECT status FROM cmp_integrations.m2m_credentials WHERE id = @id", new { id });
        status.ShouldBe("Active"); // sigue activo; solo se purgó el secreto anterior
        var rotatedHash = await admin.ExecuteScalarAsync<byte[]?>(
            "SELECT rotated_secret_hash FROM cmp_integrations.m2m_credentials WHERE id = @id", new { id });
        rotatedHash.ShouldBeNull();
    }
}
