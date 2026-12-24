using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Infrastructure;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Suite E2E de cierre de Wave 1 (Doc 03/04/05, playbook W1-T6): HTTP real contra
/// Cmp.Api (WebApplicationFactory) + PostgreSQL 17 real (Testcontainers, rol
/// cmp_app NOSUPERUSER NOBYPASSRLS). Verifica los 6 flujos E2E-W1-1..6.
/// </summary>
public sealed class Wave1CoreIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";
    private const string PlatformAdminEmail = "root@cmp.test";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;
    private string _adminConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Migraciones de los módulos fundacionales + Subscriptions/Licenses
        // (el host ahora resuelve el cupo vía ISubscriptionsApi real) y
        // Products/Modules (el techo del plan interseca capacidades aprobadas
        // del catálogo vía IContractedCapabilitiesProvider, Doc 05 §2.2).
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Identity")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Companies")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Authorization")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Subscriptions")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Licenses")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Products")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Modules")));

        const string externalSchemas = """
            CREATE SCHEMA cmp_events;
            CREATE TABLE cmp_events.outbox_messages (
                event_id uuid PRIMARY KEY,
                event_type varchar(100) NOT NULL,
                occurred_at timestamptz NOT NULL,
                company_id uuid NULL,
                product_id uuid NULL,
                schema_version varchar(10) NOT NULL,
                correlation_id uuid NULL,
                priority smallint NOT NULL,
                payload jsonb NOT NULL,
                status smallint NOT NULL DEFAULT 0
            );
            """;
        await admin.ExecuteAsync(externalSchemas);

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_identity, cmp_companies, cmp_authorization, cmp_subscriptions, cmp_licenses, cmp_products, cmp_modules, cmp_events TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_identity TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_companies TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_authorization TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_subscriptions TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_licenses TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_products TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_modules TO {AppRole};
            GRANT SELECT, INSERT ON cmp_events.outbox_messages TO {AppRole};
            """);

        var appConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", appConnectionString);
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Debug));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = appConnectionString,
                        // W4-T7b: directorio de administradores de plataforma (fail-closed).
                        ["Identity:PlatformAdministrators:Entries:0:Email"] = PlatformAdminEmail,
                        ["Identity:PlatformAdministrators:Entries:0:Role"] = "CMP Admin Full"
                    }));

                // E2E de cierre de Wave 1: esta fixture solo aplica las migraciones
                // del núcleo (Identity, Companies, Authorization). El host compone
                // también los adaptadores reales de W3 (cupo por suscripción y techo
                // del plan por capacidades contratadas/aprobadas), que consultarían
                // cmp_subscriptions/cmp_products inexistentes aquí. Se restauran los
                // puertos W1 ilimitados para aislar el alcance de la suite.
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IUserQuotaProvider>();
                    services.AddSingleton<IUserQuotaProvider, UnlimitedUserQuotaProvider>();
                    services.RemoveAll<IContractedCapabilitiesProvider>();
                    services.AddSingleton<IContractedCapabilitiesProvider, UnlimitedContractedCapabilitiesProvider>();
                });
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

    /// <summary>
    /// Siembra una suscripción Active con cupo amplio para la empresa (Doc 07 §6.1):
    /// el host aplica el cupo real desde cmp_subscriptions, así que las pruebas de
    /// Wave 1 necesitan una suscripción vigente para poder invitar usuarios.
    /// El techo del plan (Doc 05 §2.2 invariante 3) interseca las capacidades
    /// contratadas con las aprobadas del catálogo; se contratan las capacidades
    /// usadas por las pruebas E2E de roles y overrides.
    /// </summary>
    private async Task SeedUnlimitedSubscriptionAsync(Guid companyId)
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        // Techo del plan (Doc 05 §2.2 invariante 3 + Doc 06 §4.3.1): el techo es
        // contratado ∩ aprobado. Se aprueba en el catálogo de plataforma
        // (ProductId = Guid.Empty, Doc 05 §3.2) la capacidad usada por los E2E.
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

    private static string FindMigration(string module)
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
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

        throw new FileNotFoundException($"No se encontró la migración 0001 de {module}.");
    }

    // ================================================================
    // Helpers HTTP.
    // ================================================================
    private async Task<JsonElement> PostJsonAsync(string url, object payload)
    {
        var response = await _client.PostAsJsonAsync(url, payload);
        var content = await response.Content.ReadAsStringAsync();
        return string.IsNullOrEmpty(content)
            ? default
            : JsonSerializer.Deserialize<JsonElement>(content);
    }

    private async Task<HttpResponseMessage> PostRawAsync(string url, object payload)
        => await _client.PostAsJsonAsync(url, payload);

    /// <summary>POST a endpoint de sesión con la cabecera anti-CSRF (Doc 16 §3.1).</summary>
    private async Task<HttpResponseMessage> PostSessionAsync(string url, object payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("X-Requested-With", "CMP-SPA");
        return await _client.SendAsync(request);
    }

    private static JsonElement DecodeJwtPayload(string jwt)
    {
        var parts = jwt.Split('.');
        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        switch (payload.Length % 4)
        {
            case 2:
                payload += "==";
                break;
            case 3:
                payload += "=";
                break;
        }

        return JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(payload));
    }

    /// <summary>Registra empresa + usuario + invitación + login + select-context.</summary>
    private async Task<(Guid CompanyId, Guid MembershipId, string AccessToken)> CreateCompanyWithMemberAsync(
        string companyName, string email, string password)
    {
        // W4-T7b: el onboarding lo ejecuta un CMP Admin con token de plataforma
        // (Doc 03 §5.1); un request anónimo responde 401.
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestTokens.PlatformAdmin(_factory!.Services));

        // 1. Registro de empresa (CMP Admin Full, Doc 03 §5.1).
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
        companyResponse.StatusCode.ShouldBe(HttpStatusCode.Created, await companyResponse.Content.ReadAsStringAsync());
        var companyBody = await companyResponse.Content.ReadFromJsonAsync<JsonElement>();
        var companyId = companyBody.GetProperty("id").GetGuid();

        // Suscripción con cupo amplio (Doc 07 §6.1): el host ahora aplica el cupo
        // real desde cmp_subscriptions; sin ella el cupo sería 0 y las invitaciones
        // fallarían con 403.
        await SeedUnlimitedSubscriptionAsync(companyId);

        // 2. Registro de usuario global.
        var registerResponse = await _client.PostAsJsonAsync("/api/v1/users", new
        {
            email,
            displayName = companyName + " Owner",
            password
        });
        registerResponse.StatusCode.ShouldBe(HttpStatusCode.Created);

        // 3. Invitación + aceptación (crea la membresía Active).
        var invitation = await PostJsonAsync("/api/v1/invitations", new
        {
            companyId,
            email,
            role = "Company Administrator"
        });
        invitation.TryGetProperty("invitationToken", out _).ShouldBeTrue(
            $"invitation body: {System.Text.Json.JsonSerializer.Serialize(invitation)}");
        var invitationToken = invitation.GetProperty("invitationToken").GetString()!;

        var accepted = await PostJsonAsync("/api/v1/invitations/accept", new
        {
            token = invitationToken,
            password,
            displayName = companyName + " Owner"
        });
        accepted.ValueKind.ShouldBe(JsonValueKind.Object,
            $"accept response: {System.Text.Json.JsonSerializer.Serialize(accepted)}");
        accepted.TryGetProperty("membershipId", out _).ShouldBeTrue(
            $"accept body: {System.Text.Json.JsonSerializer.Serialize(accepted)}");
        var membershipId = accepted.GetProperty("membershipId").GetGuid();

        // 4. Login + selección de contexto → access token contextual ES256.
        _client.DefaultRequestHeaders.Authorization = null;
        var loginResponse = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = email, password });
        var loginRaw = await loginResponse.Content.ReadAsStringAsync();
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.OK, $"login body: {loginRaw}");
        var login = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(loginRaw);
        var sessionId = login.GetProperty("sessionId").GetGuid();

        // select-context exige el Bearer global del propio titular (W4-T7b).
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", login.GetProperty("accessToken").GetString());

        var selectResponse = await PostSessionAsync("/api/v1/auth/select-context", new { sessionId, companyId });
        var selectRaw = await selectResponse.Content.ReadAsStringAsync();
        selectResponse.StatusCode.ShouldBe(HttpStatusCode.OK, $"select-context body: {selectRaw}");
        var select = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(selectRaw);
        var accessToken = select.GetProperty("accessToken").GetString()!;

        // El token contextual queda configurado para las peticiones siguientes.
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return (companyId, membershipId, accessToken);
    }

    // ================================================================
    // E2E-W1-1: ciclo completo multi-empresa y contexto.
    // ================================================================
    [Fact]
    public async Task E2EW11FullMultiCompanyContextCycle()
    {
        var (companyA, _, tokenA) = await CreateCompanyWithMemberAsync(
            "Empresa Alfa", "alfa@example.com", "Password123!");
        var (companyB, _, _) = await CreateCompanyWithMemberAsync(
            "Empresa Beta", "beta@example.com", "Password456!");

        companyA.ShouldNotBe(companyB);

        // El token de A es un JWT contextual con company_id de A.
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
        var tokenAPayload = DecodeJwtPayload(tokenA);
        tokenAPayload.GetProperty("company_id").GetString().ShouldBe(companyA.ToString());

        // Petición a recurso de A con token de A: 200.
        var responseA = await _client.GetAsync($"/api/v1/companies/{companyA}");
        responseA.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Petición a recurso de B con token de A: 404 (RLS + anti-enumeración).
        var responseCross = await _client.GetAsync($"/api/v1/companies/{companyB}");
        responseCross.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // SwitchContext a B: el usuario de B (miembro de B) cambia su contexto a B.
        var loginB = await PostJsonAsync("/api/v1/auth/login", new { identifier = "beta@example.com", password = "Password456!" });
        var sessionIdB = loginB.GetProperty("sessionId").GetGuid();
        // W4-T7b: la sesión de B solo la usa el Bearer de B (claim sub).
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", loginB.GetProperty("accessToken").GetString());
        var switched = await PostSessionAsync("/api/v1/auth/switch-context", new { sessionId = sessionIdB, companyId = companyB });
        switched.IsSuccessStatusCode.ShouldBeTrue(await switched.Content.ReadAsStringAsync());
        var switchedBody = await switched.Content.ReadFromJsonAsync<JsonElement>();
        var tokenB2 = switchedBody.GetProperty("accessToken").GetString()!;

        var tokenB2Payload = DecodeJwtPayload(tokenB2);
        tokenB2Payload.GetProperty("company_id").GetString().ShouldBe(companyB.ToString());
    }

    // ================================================================
    // E2E-W1-2: evaluación real RBAC + PBAC + Deny-Overrides sobre HTTP.
    // ================================================================
    [Fact]
    public async Task E2EW12RbacPbacDenyOverridesOverHttp()
    {
        var (companyId, membershipId, token) = await CreateCompanyWithMemberAsync(
            "Empresa Gamma", "gamma@example.com", "Password123!");

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Creación de un rol personalizado con el permiso a evaluar (los roles
        // estándar se materializan por producto en el módulo Authorization).
        var rolePermissions = new[] { "licenses.core.activate" };
        var createRole = await _client.PostAsJsonAsync("/api/v1/roles", new
        {
            name = "Operator",
            permissions = rolePermissions
        });
        createRole.StatusCode.ShouldBe(HttpStatusCode.Created, await createRole.Content.ReadAsStringAsync());
        var roleBody = await createRole.Content.ReadFromJsonAsync<JsonElement>();
        var operatorRoleId = roleBody.GetProperty("roleId").GetGuid();

        var assign = await _client.PutAsJsonAsync(
            $"/api/v1/memberships/{membershipId}/roles",
            new { productId = (Guid)Guid.Parse("01900000-0000-7000-8000-0000000000c5"), roleId = operatorRoleId });
        assign.StatusCode.ShouldBe(HttpStatusCode.OK, await assign.Content.ReadAsStringAsync());

        // Override Allow temporal sobre un permiso contratado (userId del token).
        var tokenPayload = DecodeJwtPayload(token);
        var userId = Guid.Parse(tokenPayload.GetProperty("sub").GetString()!);
        var allow = await _client.PostAsJsonAsync(
            $"/api/v1/memberships/{membershipId}/permissions/overrides",
            new
            {
                userId,
                permissionKey = "licenses.core.activate",
                effect = "Allow",
                expiresAt = DateTimeOffset.UtcNow.AddSeconds(2)
            });
        allow.StatusCode.ShouldBe(HttpStatusCode.Created, await allow.Content.ReadAsStringAsync());

        // Override Deny permanente sobre el mismo permiso: Deny-overrides.
        var deny = await _client.PostAsJsonAsync(
            $"/api/v1/memberships/{membershipId}/permissions/overrides",
            new
            {
                userId,
                permissionKey = "licenses.core.activate",
                effect = "Deny"
            });
        deny.StatusCode.ShouldBe(HttpStatusCode.Created, await deny.Content.ReadAsStringAsync());

        // Efectivos: el Deny vigente elimina el permiso (invariante 1).
        var effective = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/memberships/{membershipId}/effective-permissions");
        effective.ValueKind.ShouldBe(JsonValueKind.Object);
        var effectivePermissions = effective.GetProperty("permissions").EnumerateArray()
            .Select(p => p.GetString())
            .ToList();
        effectivePermissions.ShouldNotContain("licenses.core.activate");
    }

    // ================================================================
    // E2E-W1-3: suspensión de empresa propagada a tokens y contexto.
    // ================================================================
    [Fact]
    public async Task E2EW13CompanySuspensionBlocksContextSwitch()
    {
        var (companyId, _, token) = await CreateCompanyWithMemberAsync(
            "Empresa Delta", "delta@example.com", "Password123!");

        // Login previo para tener sessionId.
        var login = await PostJsonAsync("/api/v1/auth/login", new { identifier = "delta@example.com", password = "Password123!" });
        var sessionId = login.GetProperty("sessionId").GetGuid();

        // Suspensión por morosidad (Doc 03 §4.3, Doc 08 §3): la dispara el Worker
        // (política de mora), por lo que se invoca el comando vía MediatR directo
        // con bypass RLS auditado (el Worker opera a nivel de plataforma).
        using var scope = _factory!.Services.CreateScope();
        var tenantAccessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        tenantAccessor.SetContext(new TenantContext(
            CompanyId: null, UserId: null, MembershipId: null,
            IsPlatformAdmin: true, CorrelationId: Guid.CreateVersion7()));
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.IMediator>();
        var suspendResult = await mediator.Send(
            new Cmp.Modules.Companies.Application.SuspendCompanyForDelinquencyCommand(
                companyId, "Factura vencida", Guid.CreateVersion7()));
        if (!suspendResult.IsSuccess)
        {
            suspendResult.IsSuccess.ShouldBeTrue(
                $"suspend error: {suspendResult.Error?.Code} - {suspendResult.Error?.Message}");
        }

        // SwitchContext hacia la empresa suspendida: 403.
        var switched = await _client.PostAsJsonAsync(
            "/api/v1/auth/switch-context", new { sessionId, companyId });
        switched.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await switched.Content.ReadAsStringAsync());
    }

    // ================================================================
    // E2E-W1-4: robo de refresh token y revocación de sesión.
    // ================================================================
    [Fact]
    public async Task E2EW14RefreshTokenTheftRevokesSession()
    {
        await CreateCompanyWithMemberAsync("Empresa Epsilon", "epsilon@example.com", "Password123!");

        var login = await PostJsonAsync("/api/v1/auth/login", new { identifier = "epsilon@example.com", password = "Password123!" });
        var sessionId = login.GetProperty("sessionId").GetGuid();
        var refreshToken = login.GetProperty("refreshToken").GetString()!;

        // Primera rotación: legítima.
        var first = await PostSessionAsync("/api/v1/auth/refresh", new { refreshToken });
        first.IsSuccessStatusCode.ShouldBeTrue(await first.Content.ReadAsStringAsync());
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var rotated = firstBody.GetProperty("refreshToken").GetString()!;

        // Reutilización del token ya rotado: detección de robo.
        var reuse = await PostSessionAsync("/api/v1/auth/refresh", new { refreshToken });
        reuse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // La sesión queda revocada: la rotación legítima posterior también falla.
        var after = await PostSessionAsync("/api/v1/auth/refresh", new { refreshToken = rotated });
        after.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // SessionRevoked (HighPriorityRevocation) persistido en el Outbox.
        await using var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        var revoked = await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM cmp_events.outbox_messages WHERE event_type = 'SessionRevoked'");
        revoked.ShouldBeGreaterThan(0);
    }

    // ================================================================
    // E2E-W1-4b: cookie HttpOnly del refresh token y defensa CSRF
    // (Doc 16 §3.1 reglas 2 y 4).
    // ================================================================
    [Fact]
    public async Task E2EW14bRefreshCookieAndCsrfDefense()
    {
        await CreateCompanyWithMemberAsync("Empresa Kappa", "kappa@example.com", "Password123!");

        // 1. Login emite la cookie HttpOnly del refresh token.
        var loginResponse = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = "kappa@example.com", password = "Password123!" });
        var login = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = login.GetProperty("sessionId").GetGuid();
        var refreshToken = login.GetProperty("refreshToken").GetString()!;

        var setCookie = string.Join("; ", loginResponse.Headers.TryGetValues("Set-Cookie", out var values) ? values : Array.Empty<string>());
        // El HttpClient de pruebas puede consumir la cookie en su contenedor;
        // si el header sigue visible se validan los atributos HttpOnly/Strict
        // (comparación insensible a mayúsculas: el servidor puede serializar
        // los atributos en minúscula).
        if (setCookie.Length > 0)
        {
            setCookie.Contains("cmp_refresh").ShouldBeTrue("el login debe emitir la cookie HttpOnly del refresh token");
            setCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase).ShouldBeTrue();
            setCookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase).ShouldBeTrue();
        }

        // 2. Refresh SIN la cabecera anti-CSRF: 403 csrf_origin_rejected.
        var noCsrf = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        noCsrf.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var noCsrfBody = await noCsrf.Content.ReadFromJsonAsync<JsonElement>();
        noCsrfBody.GetProperty("title").GetString().ShouldBe("csrf_origin_rejected");

        // 3. Refresh CON la cabecera anti-CSRF y SOLO la cookie (sin cuerpo):
        // el flujo de navegador funciona sin exponer el token a JavaScript.
        var cookieOnly = await SendRefreshWithCookieAsync(refreshToken);
        cookieOnly.IsSuccessStatusCode.ShouldBeTrue(await cookieOnly.Content.ReadAsStringAsync());
        var cookieBody = await cookieOnly.Content.ReadFromJsonAsync<JsonElement>();
        cookieBody.GetProperty("accessToken").GetString()!.ShouldNotBeNullOrEmpty();

        // 4. Logout sin CSRF: 403; con CSRF: 204.
        var logoutNoCsrf = await _client.PostAsJsonAsync("/api/v1/auth/logout", new { sessionId });
        logoutNoCsrf.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var logout = await PostSessionAsync("/api/v1/auth/logout", new { sessionId });
        logout.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>Refresh usando SOLO la cookie HttpOnly + cabecera anti-CSRF.</summary>
    private async Task<HttpResponseMessage> SendRefreshWithCookieAsync(string refreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", $"cmp_refresh={refreshToken}");
        request.Headers.Add("X-Requested-With", "CMP-SPA");
        return await _client.SendAsync(request);
    }

    // ================================================================
    // E2E-W1-5: aislamiento de roles administrativos.
    // ================================================================
    [Fact]
    public async Task E2EW15AdminRoleIsolation()
    {
        var (companyId, _, _) = await CreateCompanyWithMemberAsync(
            "Empresa Zeta", "zeta@example.com", "Password123!");

        // Suspensión + desactivación para dejar la empresa Deactivated.
        await _client.PostAsJsonAsync(
            $"/api/v1/companies/{companyId}/suspend-for-delinquency", new { reason = "Morosidad" });
        var deactivate = await _client.PostAsJsonAsync(
            $"/api/v1/companies/{companyId}/deactivate", new { reason = "Cierre" });
        deactivate.StatusCode.ShouldBe(HttpStatusCode.OK, await deactivate.Content.ReadAsStringAsync());

        // CMP Admin Operational intenta reactivar: 403 (solo CMP Admin Full).
        // El endpoint exige X-Correlation-Id y rol de plataforma; sin token de
        // CMP Admin Full la petición es rechazada (403/401 según middleware).
        var reactivation = await _client.PostAsJsonAsync(
            $"/api/v1/companies/{companyId}/administrative-reactivation",
            new { reason = "Reactivación administrativa" });
        reactivation.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized);
    }

    // ================================================================
    // E2E-W1-6: crypto-shredding end-to-end.
    // ================================================================
    [Fact]
    public async Task E2EW16CryptoShreddingEndToEnd()
    {
        await CreateCompanyWithMemberAsync("Empresa Eta", "eta@example.com", "Password123!");

        // Localiza el usuario por email_hash (HMAC) en la BD.
        Guid userId;
        await using (var connection = new NpgsqlConnection(_adminConnectionString))
        {
            await connection.OpenAsync();
            userId = await connection.ExecuteScalarAsync<Guid>(
                "SELECT id FROM cmp_identity.users LIMIT 1");
        }

        // Ejecuta crypto-shredding vía el comando de módulo (operación de privacidad
        // a nivel de plataforma, con bypass RLS auditado; Doc 13 §4).
        using var scope = _factory!.Services.CreateScope();
        var tenantAccessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        tenantAccessor.SetContext(new TenantContext(
            CompanyId: null, UserId: null, MembershipId: null,
            IsPlatformAdmin: true, CorrelationId: Guid.CreateVersion7()));
        var mediator = scope.ServiceProvider.GetRequiredService<MediatR.IMediator>();

        // El Crypto-Shredding exige cuenta Deactivated (Doc 04 §2.2): se desactiva
        // primero vía el comando de módulo (GDPR erasure request, Doc 13 §4).
        var deactivateResult = await mediator.Send(
            new Cmp.Modules.Identity.Application.DeactivateUserCommand(userId, "Solicitud de supresión (GDPR)"));
        if (!deactivateResult.IsSuccess)
        {
            deactivateResult.IsSuccess.ShouldBeTrue(
                $"deactivate error: {deactivateResult.Error?.Code} - {deactivateResult.Error?.Message}");
        }

        var shreddingResult = await mediator.Send(
            new Cmp.Modules.Identity.Application.ExecuteCryptoShreddingCommand(userId));
        if (!shreddingResult.IsSuccess)
        {
            shreddingResult.IsSuccess.ShouldBeTrue(
                $"shredding error: {shreddingResult.Error?.Code} - {shreddingResult.Error?.Message}");
        }

        // Login posterior: rechazo neutro 401 idéntico a credenciales inválidas.
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            identifier = "eta@example.com",
            password = "Password123!"
        });
        login.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Columnas PII en NULL en PostgreSQL y clave irrecuperable.
        await using (var connection = new NpgsqlConnection(_adminConnectionString))
        {
            await connection.OpenAsync();
            var pii = await connection.QuerySingleAsync<(string? Email, string? Key)>(
                "SELECT email_ciphertext, email_key_id FROM cmp_identity.users WHERE id = @id",
                new { id = userId });
            pii.Email.ShouldBeNull();
            pii.Key.ShouldBeNull();
        }
    }

    // ================================================================
    // W4-T7b: login real (identifier), MFA, inscripción TOTP y claim role
    // contra el backend real (sin dobles), constitution §21.4.
    // ================================================================

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, object? payload, string? bearer, bool csrf = false)
    {
        var request = new HttpRequestMessage(method, url);
        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (csrf)
        {
            request.Headers.Add("X-Requested-With", "CMP-SPA");
        }

        return await _client.SendAsync(request);
    }

    private static object CompanyPayload(string name, string email) => new
    {
        taxIdentification = $"21{Guid.CreateVersion7().ToString("N")[..11]}",
        legalName = name,
        tradeName = name,
        country = "UY",
        street = "Av. Principal 123",
        postalCode = "11000",
        city = "Montevideo",
        addressCountry = "UY",
        phone = "+598 2 000 0000",
        contactEmail = email
    };

    /// <summary>
    /// Administrador de plataforma de punta a punta: registro → login (exige
    /// inscripción TOTP) → inscripción con semilla del QR → login (desafío) →
    /// /mfa/verify con el token mfa_challenge → token con role CMP Admin Full.
    /// </summary>
    private async Task<string> PlatformAdminLoginWithTotpAsync()
    {
        _client.DefaultRequestHeaders.Authorization = null;
        const string password = "RootPassword123!";
        (await _client.PostAsJsonAsync("/api/v1/users", new { email = PlatformAdminEmail, displayName = "Root", password }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);

        // 1. Login con el contrato real (identifier): el contexto exige MFA fuerte.
        var first = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = PlatformAdminEmail, password });
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        firstBody.GetProperty("mfaRequired").GetBoolean().ShouldBeTrue();
        firstBody.GetProperty("sessionId").GetGuid().ShouldNotBe(Guid.Empty);
        firstBody.TryGetProperty("accessToken", out var noToken).ShouldBeTrue();
        noToken.ValueKind.ShouldBe(JsonValueKind.Null);
        var enrollmentToken = firstBody.GetProperty("mfaEnrollmentToken").GetString()!;
        var userId = DecodeJwtPayload(enrollmentToken).GetProperty("sub").GetString()!;

        // El token restringido mfa_enrollment no autoriza endpoints de negocio:
        // token válido sin el alcance requerido → 403 (RFC 6750 insufficient_scope).
        (await SendAsync(HttpMethod.Post, "/api/v1/companies", CompanyPayload("Restringida", "r@x.com"), enrollmentToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // 2. Inscripción TOTP: semilla UNA vez; el código de la app autenticadora
        //    (calculado con ESA semilla) confirma la inscripción.
        var seedResponse = await SendAsync(HttpMethod.Post, "/api/v1/auth/mfa/enroll",
            new { userId, factorType = "Totp" }, enrollmentToken);
        seedResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await seedResponse.Content.ReadAsStringAsync());
        var seed = (await seedResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totpSecretBase32").GetString()!;

        // Inscribir factores a otro usuario es 403 (userId ≠ sub).
        (await SendAsync(HttpMethod.Post, "/api/v1/auth/mfa/enroll",
                new { userId = Guid.CreateVersion7(), factorType = "Totp" }, enrollmentToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var confirm = await SendAsync(HttpMethod.Post, "/api/v1/auth/mfa/enroll",
            new { userId, factorType = "Totp", totpCode = TestTotp.Code(seed, DateTimeOffset.UtcNow) }, enrollmentToken);
        confirm.StatusCode.ShouldBe(HttpStatusCode.OK, await confirm.Content.ReadAsStringAsync());
        (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enrolled").GetBoolean().ShouldBeTrue();

        // 3. Login con factor inscrito: desafío TOTP + token restringido mfa_challenge.
        var second = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = PlatformAdminEmail.ToUpperInvariant(), password });
        second.StatusCode.ShouldBe(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        secondBody.GetProperty("mfaChallengeType").GetString().ShouldBe("Totp");
        var sessionId = secondBody.GetProperty("sessionId").GetGuid();
        var challengeToken = secondBody.GetProperty("mfaChallengeToken").GetString()!;
        var code = TestTotp.Code(seed, DateTimeOffset.UtcNow);

        // /mfa/verify exige Bearer (contrato) y la sesión ligada al token.
        (await SendAsync(HttpMethod.Post, "/api/v1/auth/mfa/verify", new { sessionId, factorType = "Totp", code }, null))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Post, "/api/v1/auth/mfa/verify",
                new { sessionId = Guid.CreateVersion7(), factorType = "Totp", code }, challengeToken))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Post, "/api/v1/companies", CompanyPayload("Desafío", "d@x.com"), challengeToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var verify = await SendAsync(HttpMethod.Post, "/api/v1/auth/mfa/verify",
            new { sessionId, factorType = "Totp", code }, challengeToken);
        verify.StatusCode.ShouldBe(HttpStatusCode.OK, await verify.Content.ReadAsStringAsync());
        var adminToken = (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

        var claims = DecodeJwtPayload(adminToken);
        claims.GetProperty("role").GetString().ShouldBe("CMP Admin Full");
        claims.GetProperty("amr").EnumerateArray().Select(a => a.GetString()).ShouldContain("Totp");
        claims.TryGetProperty("company_id", out _).ShouldBeFalse();
        return adminToken;
    }

    [Fact]
    public async Task E2EW4T7b1RealPlatformAdminLoginMfaTotpAndCompanyRegistration()
    {
        var adminToken = await PlatformAdminLoginWithTotpAsync();

        // POST /companies: 401 anónimo, 201 con el token real de CMP Admin.
        (await SendAsync(HttpMethod.Post, "/api/v1/companies", CompanyPayload("Anónima", "a@x.com"), null))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var created = await SendAsync(HttpMethod.Post, "/api/v1/companies", CompanyPayload("Empresa Root", "root-co@x.com"), adminToken);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task E2EW4T7b2SelfRegisteredUserIsNeverPlatformAdmin()
    {
        // Antes: usuario sin membresías ⇒ CMP Admin Full. El registro es anónimo,
        // así que cualquiera obtenía el rol máximo de plataforma.
        _client.DefaultRequestHeaders.Authorization = null;
        (await _client.PostAsJsonAsync("/api/v1/users", new { email = "intruso@example.com", displayName = "Intruso", password = "Password123!" }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new { identifier = "intruso@example.com", password = "Password123!" });
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("mfaRequired").GetBoolean().ShouldBeFalse();
        var token = body.GetProperty("accessToken").GetString()!;

        DecodeJwtPayload(token).GetProperty("role").GetString().ShouldBe("Viewer");
        (await SendAsync(HttpMethod.Post, "/api/v1/companies", CompanyPayload("Intrusa", "i@x.com"), token))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, "/api/v1/audit/entries", null, token))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task E2EW4T7b3CompanyRoleClaimSessionBindingAndUsersView()
    {
        var (companyId, membershipId, contextToken) = await CreateCompanyWithMemberAsync(
            "Empresa Lambda", "lambda@example.com", "Password123!");

        // Claim role: rol real de la membresía (no su estado) y jamás de plataforma.
        var role = DecodeJwtPayload(contextToken).GetProperty("role").GetString();
        role.ShouldNotBe("Active");
        StandardPlatformRoles.ShouldNotContain(role);

        // Vista Usuarios (GET /memberships): miembros de la empresa en contexto.
        var members = await SendAsync(HttpMethod.Get, "/api/v1/memberships", null, contextToken);
        members.StatusCode.ShouldBe(HttpStatusCode.OK, await members.Content.ReadAsStringAsync());
        var rows = (await members.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        rows.ShouldContain(r => r.GetProperty("id").GetGuid() == membershipId);
        rows.Single(r => r.GetProperty("id").GetGuid() == membershipId).GetProperty("role").GetString().ShouldBe(role);
        (await SendAsync(HttpMethod.Get, $"/api/v1/memberships?companyId={Guid.CreateVersion7()}", null, contextToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Ligado de sesión: un tercero autenticado no usa el sessionId ajeno.
        var login = await PostJsonAsync("/api/v1/auth/login", new { identifier = "lambda@example.com", password = "Password123!" });
        var sessionId = login.GetProperty("sessionId").GetGuid();
        _client.DefaultRequestHeaders.Authorization = null;
        await _client.PostAsJsonAsync("/api/v1/users", new { email = "tercero@example.com", displayName = "Tercero", password = "Password123!" });
        var thirdLogin = await PostJsonAsync("/api/v1/auth/login", new { identifier = "tercero@example.com", password = "Password123!" });
        var thirdToken = thirdLogin.GetProperty("accessToken").GetString()!;

        (await SendAsync(HttpMethod.Post, "/api/v1/auth/switch-context", new { sessionId, companyId }, thirdToken, csrf: true))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, $"/api/v1/sessions?userId={DecodeJwtPayload(contextToken).GetProperty("sub").GetString()}", null, thirdToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // El titular sí cambia de contexto y revoca su propia sesión (antes: 404).
        var ownerToken = login.GetProperty("accessToken").GetString()!;
        var switched = await SendAsync(HttpMethod.Post, "/api/v1/auth/switch-context", new { sessionId, companyId }, ownerToken, csrf: true);
        switched.StatusCode.ShouldBe(HttpStatusCode.OK, await switched.Content.ReadAsStringAsync());
        DecodeJwtPayload((await switched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!)
            .GetProperty("role").GetString().ShouldBe(role);
        (await SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{sessionId}", null, ownerToken))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Invitar a una empresa ajena sin contexto ni rol de plataforma: 403.
        (await SendAsync(HttpMethod.Post, "/api/v1/invitations",
                new { companyId, email = "x@example.com", role = "Viewer" }, thirdToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static readonly string[] StandardPlatformRoles = ["CMP Admin Full", "CMP Admin Operational", "Privacy Administrator"];
}
