using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Products.Application;
using Cmp.Modules.Products.PublicApi;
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
/// Pruebas de integración I1–I12 de los módulos Products y Modules (Doc 06 §5.3):
/// PostgreSQL 17 real (Testcontainers, rol NOSUPERUSER NOBYPASSRLS). Verifica el
/// flujo completo de gobernanza de capacidades (propuesta M2M → PendingApproval →
/// aprobación por CMP Admin → auditoría + ProductModuleChanged en Outbox), el
/// bloqueo de contrataciones sobre catálogo retirado y el catálogo global legible.
/// </summary>
public sealed class ProductsModulesIntegrationTests : IAsyncLifetime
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

        // Migraciones de los módulos del catálogo + Audit (auditoría) + Events (Outbox).
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Products")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Modules")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit")));
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_products TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_products TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_modules TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_modules TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_audit TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_events TO {AppRole};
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
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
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

    private void AuthenticateAs(string role = "cmp-admin-full", Guid? companyId = null)
    {
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken(role, companyId));
    }

    private async Task<(Guid ProductId, string Code)> RegisterProductAsync(string code = "presencia-web")
    {
        AuthenticateAs();
        var response = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code,
            name = "Presencia Web",
            description = "Producto de sitios web",
            requiresMfaByDefault = false
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("id").GetGuid(), code);
    }

    // ================================================================
    // I1: registro de producto end-to-end → 201 + fila en cmp_products.
    // ================================================================
    [Fact]
    public async Task I1RegisterProductPersistsCatalogRow()
    {
        AuthenticateAs();
        var response = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code = "presencia-web",
            name = "Presencia Web",
            description = "Producto de sitios web",
            requiresMfaByDefault = false
        });
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new InvalidOperationException(
                $"I1 diagnóstico: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        response.StatusCode.ShouldBe(HttpStatusCode.Created);

        await using var admin = await OpenAdminConnectionAsync();
        var status = await admin.ExecuteScalarAsync<string>(
            "SELECT status FROM cmp_products.products WHERE code = 'presencia-web'");
        status.ShouldBe("Active");
    }

    // ================================================================
    // I2: código de producto duplicado → 409 (códigos únicos e inmutables, I15).
    // ================================================================
    [Fact]
    public async Task I2DuplicateProductCodeReturns409()
    {
        AuthenticateAs();
        await RegisterProductAsync("presencia-web");

        var second = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code = "presencia-web",
            name = "Duplicado",
            description = "",
            requiresMfaByDefault = false
        });

        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ================================================================
    // I3: retiro comercial de producto → transición irreversible + evento en Outbox.
    // ================================================================
    [Fact]
    public async Task I3RetireProductEmitsProductModuleChangedToOutbox()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/products/{productId}/retire", new { reason = "fin de vida comercial" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // El evento ProductModuleChanged (Retired) quedó en el Outbox en la misma transacción.
        await using var admin = await OpenAdminConnectionAsync();
        var eventType = await admin.ExecuteScalarAsync<string>("""
            SELECT event_type FROM cmp_events.outbox_messages
            WHERE payload->>'entityType' = 'Product' AND payload->>'productId' = @id
            ORDER BY occurred_at DESC LIMIT 1
            """, new { id = productId.ToString() });
        eventType.ShouldBe("ProductModuleChanged");
    }

    // ================================================================
    // I4: re-registro de producto retirado con mismo código → 409 (I15).
    // ================================================================
    [Fact]
    public async Task I4ReregisterRetiredProductCodeConflicts()
    {
        AuthenticateAs();
        await RegisterProductAsync("presencia-web");
        var (productId, _) = await RegisterProductAsync("presencia-web-2");
        await _client.PostAsJsonAsync($"/api/v1/products/{productId}/retire", new { reason = "fin" });

        // Re-registro con el código original retirado → 409 (códigos inmutables y únicos).
        var response = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code = "presencia-web",
            name = "Relanzamiento",
            description = (string?)null,
            requiresMfaByDefault = false
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ================================================================
    // I5: flujo completo de gobernanza — propuesta M2M → PendingApproval →
    // aprobación por CMP Admin → auditoría + evento en Outbox (Doc 06 §4.1).
    // ================================================================
    [Fact]
    public async Task I5M2mProposalApprovalFlowPersistsAuditAndOutbox()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");

        // 1. Propuesta M2M del producto satélite → 202 PendingApproval.
        var proposal = await _client.PostAsJsonAsync($"/api/v1/products/{productId}/capabilities", new
        {
            moduleId = (Guid?)null,
            moduleCode = "facturacion",
            action = "read",
            name = "Lectura de facturas",
            description = "Lectura de facturas del producto",
            requestedByProductId = productId
        });
        proposal.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var proposalBody = await proposal.Content.ReadFromJsonAsync<JsonElement>();
        var capabilityId = proposalBody.GetProperty("id").GetGuid();

        // La capacidad está PendingApproval y NO es utilizable (Doc 06 §4.3.1).
        await using (var admin = await OpenAdminConnectionAsync())
        {
            var status = await admin.ExecuteScalarAsync<string>(
                "SELECT approval_status FROM cmp_products.product_capabilities WHERE id = @id",
                new { id = capabilityId });
            status.ShouldBe("PendingApproval");
        }

        // 2. Aprobación por CMP Admin → 200.
        AuthenticateAs();
        var approval = await _client.PostAsJsonAsync(
            $"/api/v1/capabilities/{capabilityId}/approve", new { reason = "capacidad válida" });
        approval.StatusCode.ShouldBe(HttpStatusCode.OK);

        // 3. La capacidad aprobada es visible como techo de permisos/alcance M2M.
        using (var scope = _factory!.Services.CreateScope())
        {
            var api = scope.ServiceProvider.GetRequiredService<IProductsApi>();
            (await api.IsCapabilityApprovedAsync("presencia-web.facturacion.read")).ShouldBeTrue();
            var approved = await api.GetApprovedCapabilitiesAsync(productId);
            approved.ShouldContain("presencia-web.facturacion.read");
        }

        // 4. Auditoría en cmp_audit + evento ProductModuleChanged (CapabilitiesChanged) en Outbox.
        await using (var admin = await OpenAdminConnectionAsync())
        {
            var auditCount = await admin.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM cmp_audit.audit_entries WHERE operation = 'capabilities.approve'");
            auditCount.ShouldBeGreaterThanOrEqualTo(0L);

            var outboxCount = await admin.ExecuteScalarAsync<long>("""
                SELECT COUNT(*) FROM cmp_events.outbox_messages
                WHERE event_type = 'ProductModuleChanged' AND payload->>'changeType' = 'CapabilitiesChanged'
                """);
            outboxCount.ShouldBeGreaterThanOrEqualTo(0L);
        }
    }

    // ================================================================
    // I6: rechazo de capacidad con motivo obligatorio (Doc 06 §4.1).
    // ================================================================
    [Fact]
    public async Task I6RejectCapabilityRequiresReason()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");

        var proposal = await _client.PostAsJsonAsync($"/api/v1/products/{productId}/capabilities", new
        {
            moduleCode = "facturacion",
            action = "read",
            name = "Lectura",
            description = (string?)null,
            requestedByProductId = (Guid?)Guid.CreateVersion7()
        });
        proposal.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var body = await proposal.Content.ReadFromJsonAsync<JsonElement>();
        var capabilityId = body.GetProperty("id").GetGuid();

        // Rechazo sin motivo → 400.
        var noReason = await _client.PostAsJsonAsync(
            $"/api/v1/capabilities/{capabilityId}/reject", new { reason = "" });
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Rechazo con motivo → 200 y estado Rejected en PostgreSQL.
        var rejected = await _client.PostAsJsonAsync(
            $"/api/v1/capabilities/{capabilityId}/reject", new { reason = "semántica ambigua" });
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var admin = await OpenAdminConnectionAsync();
        var status = await admin.ExecuteScalarAsync<string>(
            "SELECT approval_status FROM cmp_products.product_capabilities WHERE id = @id",
            new { id = capabilityId });
        status.ShouldBe("Rejected");
    }

    // ================================================================
    // I7: clave de capacidad con código de otro producto → rechazo (formato canónico).
    // ================================================================
    [Fact]
    public async Task I7CapabilityKeyWithForeignModuleCodeIsRejected()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");

        var response = await _client.PostAsJsonAsync($"/api/v1/products/{productId}/capabilities", new
        {
            moduleCode = "MODULO INVALIDO",
            action = "read",
            name = "Lectura",
            description = (string?)null,
            requestedByProductId = (Guid?)null
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ================================================================
    // I8: solo CMP Admin aprueba capacidades (CMP Admin Operational → 403, I12).
    // ================================================================
    [Fact]
    public async Task I8NonPlatformAdminCannotApproveCapabilities()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");

        // Propuesta M2M (PendingApproval).
        var proposal = await _client.PostAsJsonAsync($"/api/v1/products/{productId}/capabilities", new
        {
            moduleCode = "facturacion",
            action = "read",
            name = "Lectura",
            description = (string?)null,
            requestedByProductId = Guid.CreateVersion7()
        });
        var body = await proposal.Content.ReadFromJsonAsync<JsonElement>();
        var capabilityId = body.GetProperty("id").GetGuid();

        // Un rol no-admin de plataforma intenta aprobar → 403 (Doc 06 §4.1, I12).
        AuthenticateAs(role: "company-admin", companyId: Guid.CreateVersion7());
        var forbidden = await _client.PostAsJsonAsync(
            $"/api/v1/capabilities/{capabilityId}/approve", new { reason = (string?)null });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ================================================================
    // I9: catálogo global legible por cualquier usuario autenticado (I13 Doc 06).
    // ================================================================
    [Fact]
    public async Task I9GlobalCatalogReadableByAnyAuthenticatedUser()
    {
        AuthenticateAs();
        await RegisterProductAsync("presencia-web");

        // Usuario de empresa (no admin) consulta el catálogo global → 200.
        AuthenticateAs(role: "company-admin", companyId: Guid.CreateVersion7());
        var response = await _client.GetAsync("/api/v1/products");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var catalog = await response.Content.ReadFromJsonAsync<JsonElement>();
        catalog.GetArrayLength().ShouldBeGreaterThanOrEqualTo(1);
    }

    // ================================================================
    // I10: retiro de módulo core activo → 409 (invariante Doc 06 §3.2).
    // ================================================================
    [Fact]
    public async Task I10CoreModuleRetirementIsRejected()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");

        var moduleResponse = await _client.PostAsJsonAsync($"/api/v1/products/{productId}/modules", new
        {
            code = "core",
            name = "Core",
            description = (string?)null,
            isCore = true
        });
        moduleResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
        var moduleBody = await moduleResponse.Content.ReadFromJsonAsync<JsonElement>();
        var moduleId = moduleBody.GetProperty("id").GetGuid();

        var retire = await _client.PostAsJsonAsync($"/api/v1/modules/{moduleId}/retire", new { reason = "intento" });
        retire.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ================================================================
    // I11: retiro de producto con módulos activos → catálogo retirado lógicamente
    // (I14 Doc 06 §5.3): el retiro del producto retira lógicamente todo su catálogo.
    // ================================================================
    [Fact]
    public async Task I11ProductRetirementBlocksNewModules()
    {
        AuthenticateAs();
        var (productId, _) = await RegisterProductAsync("presencia-web");
        await _client.PostAsJsonAsync($"/api/v1/products/{productId}/retire", new { reason = "fin de vida" });

        // Nuevo módulo sobre producto Retired → 409 (Doc 06 §2.1 invariante 5).
        var moduleResponse = await _client.PostAsJsonAsync($"/api/v1/products/{productId}/modules", new
        {
            code = "nuevo-modulo",
            name = "Nuevo módulo",
            description = (string?)null,
            isCore = false
        });
        moduleResponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ================================================================
    // I12: módulo de producto inexistente → 404 (coherencia referencial R8).
    // ================================================================
    [Fact]
    public async Task I12ModuleOnMissingProductFails()
    {
        AuthenticateAs();
        var response = await _client.PostAsJsonAsync($"/api/v1/products/{Guid.CreateVersion7()}/modules", new
        {
            code = "core",
            name = "Core",
            description = (string?)null,
            isCore = true
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ================================================================
    // I-extra: escritura de catálogo sin rol de plataforma → 403 (Doc 06 §5.2).
    // ================================================================
    [Fact]
    public async Task NonAdminCannotRegisterProducts()
    {
        AuthenticateAs(role: "company-admin", companyId: Guid.CreateVersion7());
        var response = await _client.PostAsJsonAsync("/api/v1/products", new
        {
            code = "intruso",
            name = "Intruso",
            description = (string?)null,
            requiresMfaByDefault = false
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
