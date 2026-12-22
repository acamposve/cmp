using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Application.Handlers;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Authorization.Infrastructure;
using Cmp.Modules.Identity.PublicApi;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas I1–I8, I12, I13, I14 del Doc 05 §5.3 sobre PostgreSQL real (Testcontainers):
/// aislamiento RLS entre empresas, Deny-overrides, expiración temporal en el borde
/// exacto, techo del plan, UserRoleChanged en Outbox y exclusiones de roles admin.
/// </summary>
public sealed class AuthorizationIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private static readonly Guid CompanyA = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid CompanyB = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid ProductId = Guid.Parse("01900000-0000-7000-8000-000000000003");

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        var migrationSql = await File.ReadAllTextAsync(FindMigrationPath());
        await admin.ExecuteAsync(migrationSql);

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

        await admin.ExecuteAsync($"GRANT USAGE ON SCHEMA cmp_authorization, cmp_events TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_authorization TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT ON cmp_events.outbox_messages TO {AppRole};");

        var builder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        };
        _appConnectionString = builder.ConnectionString;
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    private static string FindMigrationPath()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null && !File.Exists(Path.Combine(
            current.FullName, "src", "modules", "Authorization",
            "Cmp.Modules.Authorization.Infrastructure", "Migrations", "0001_create_authorization.sql")))
        {
            current = current.Parent!;
        }

        if (current is null)
        {
            throw new FileNotFoundException("No se encontró 0001_create_authorization.sql desde el output de pruebas.");
        }

        return Path.Combine(
            current.FullName, "src", "modules", "Authorization",
            "Cmp.Modules.Authorization.Infrastructure", "Migrations", "0001_create_authorization.sql");
    }

    private AuthScope CreateScope(Guid? tenantCompanyId, bool bypassRls)
    {
        var accessor = new AsyncLocalTenantContextAccessor();
        accessor.SetContext(new TenantContext(
            tenantCompanyId, null, null, bypassRls, Guid.CreateVersion7()));

        var options = new DbContextOptionsBuilder<AuthorizationDbContext>()
            .UseNpgsql(_appConnectionString)
            .AddInterceptors(new TenantSessionInterceptor(accessor))
            .Options;

        var dbContext = new AuthorizationDbContext(options, accessor);
        var capabilities = new FixedCapabilitiesProvider();

        return new AuthScope(
            accessor,
            dbContext,
            capabilities,
            new RoleRepository(dbContext),
            new MembershipProductRoleRepository(dbContext),
            new MembershipPermissionOverrideRepository(dbContext),
            new TestOutboxWriter());
    }

    private sealed record AuthScope(
        AsyncLocalTenantContextAccessor Accessor,
        AuthorizationDbContext DbContext,
        FixedCapabilitiesProvider Capabilities,
        RoleRepository Roles,
        MembershipProductRoleRepository Assignments,
        MembershipPermissionOverrideRepository Overrides,
        TestOutboxWriter Outbox);

    private static async Task SaveAsync(AuthScope scope)
    {
        await using var tx = await scope.DbContext.Database.BeginTransactionAsync();
        await scope.DbContext.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>
    /// Evalúa permisos dentro de una transacción: el TenantSessionInterceptor fija
    /// app.current_company_id al iniciarla (en producción lo hace UnitOfWorkBehavior).
    /// </summary>
    private static async Task<IReadOnlySet<PermissionKey>> EvaluateAsync(
        AuthScope scope, Guid membershipId, Guid productId, IContractedCapabilitiesProvider? capabilities = null)
    {
        await using var tx = await scope.DbContext.Database.BeginTransactionAsync();
        var evaluation = new AuthorizationEvaluationService(
            scope.DbContext, capabilities ?? scope.Capabilities);
        return await evaluation.GetEffectivePermissionsAsync(membershipId, productId);
    }

    /// <summary>Techo del plan fijo para pruebas: claves de licencias y billing.</summary>
    private sealed class FixedCapabilitiesProvider : IContractedCapabilitiesProvider
    {
        public Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
            Guid companyId, Guid productId, CancellationToken ct = default)
        {
            IReadOnlySet<PermissionKey> capabilities = new HashSet<PermissionKey>
            {
                PermissionKey.Create("licenses.core.activate")!,
                PermissionKey.Create("licenses.core.view")!,
                PermissionKey.Create("billing.core.manage")!
            };

            return Task.FromResult(capabilities);
        }
    }

    private static PermissionKey Key(string value) => PermissionKey.Create(value)!;

    // ================================================================
    // I1: evaluación con contexto de empresa A → solo roles/overrides de A (RLS).
    // ================================================================
    [Fact]
    public async Task I1EvaluationInCompanyAContextOnlySeesCompanyAData()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);

        // Rol personalizado de A con permiso contratado.
        var roleA = Role.CreateCustom(CompanyA, RoleName.Create("AuditorA")!, DateTimeOffset.UtcNow);
        roleA.AddPermission(Key("licenses.core.view"), DateTimeOffset.UtcNow);
        await scope.Roles.AddAsync(roleA);
        await SaveAsync(scope);

        var assignment = MembershipProductRole.Assign(
            Guid.NewGuid(), CompanyA, new ProductId(ProductId), roleA.Id, DateTimeOffset.UtcNow);
        await scope.Assignments.AddAsync(assignment);
        await SaveAsync(scope);

        // Evaluacion desde contexto A: ve el rol de A.
        var effective = await EvaluateAsync(scope, assignment.MembershipId, ProductId);

        effective.ShouldContain(Key("licenses.core.view"));
    }

    // ================================================================
    // I2: override de empresa B visible desde contexto A → 0 filas (RLS).
    // ================================================================
    [Fact]
    public async Task I2CompanyBOverrideIsInvisibleFromCompanyAContext()
    {
        // Crea override de B con bypass.
        var scopeB = CreateScope(tenantCompanyId: CompanyB, bypassRls: true);
        var overrideB = MembershipPermissionOverride.Grant(
            Guid.NewGuid(), CompanyB, Key("licenses.core.view"), PermissionEffect.Allow,
            Guid.NewGuid(), null, DateTimeOffset.UtcNow);
        await scopeB.Overrides.AddAsync(overrideB);
        await SaveAsync(scopeB);

        // Contexto A: no ve el override de B (RLS).
        var scopeA = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var visible = await scopeA.Overrides.ListVigentByMembershipAsync(
            overrideB.MembershipId, DateTimeOffset.UtcNow);

        visible.ShouldBeEmpty();
    }

    // ================================================================
    // I3: creación de rol personalizado con permiso no contratado → 400.
    // ================================================================
    [Fact]
    public async Task I3CustomRoleWithUncontractedPermissionIsRejected()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var roles = new FakeRoleRepository();
        var capabilities = new EmptyCapabilities();

        var handler = new CreateCustomRoleCommandHandler(roles, capabilities);
        var result = await handler.Handle(
            new CreateCustomRoleCommand(CompanyA, "Premium", ["premium.core.use"]),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("permission_not_contracted");
    }

    private sealed class FakeRoleRepository : IRoleRepository
    {
        public Task<Role?> GetByIdAsync(RoleId id, CancellationToken ct = default) => Task.FromResult<Role?>(null);

        public Task<IReadOnlyList<Role>> ListForCompanyAsync(Guid companyId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Role>>([]);

        public Task<Role?> FindByNameAsync(Guid? companyId, RoleName name, CancellationToken ct = default)
            => Task.FromResult<Role?>(null);

        public Task AddAsync(Role role, CancellationToken ct = default) => Task.CompletedTask;

        public Task UpdateAsync(Role role, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> HasAssignmentsAsync(RoleId id, CancellationToken ct = default) => Task.FromResult(false);

        public Task DeleteAsync(Role role, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class EmptyCapabilities : IContractedCapabilitiesProvider
    {
        public Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
            Guid companyId, Guid productId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<PermissionKey>>(new HashSet<PermissionKey>());
    }

    // ================================================================
    // I4: expiración de permiso temporal sin job de limpieza → la evaluación
    //     deja de concederlo inmediatamente tras expires_at.
    // ================================================================
    [Fact]
    public async Task I4TemporaryPermissionExpiresWithoutCleanupJob()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var membershipId = Guid.NewGuid();

        var now = DateTimeOffset.UtcNow;
        var overrideEntity = MembershipPermissionOverride.Grant(
            membershipId, CompanyA, Key("billing.core.manage"), PermissionEffect.Allow,
            Guid.NewGuid(), now.AddSeconds(2), now);
        await scope.Overrides.AddAsync(overrideEntity);
        await SaveAsync(scope);

        // Vigente ahora (sin rol: solo el override Allow).
        var before = await EvaluateAsync(scope, membershipId, ProductId);
        before.ShouldContain(Key("billing.core.manage"));

        // Espera a que expire: la evaluacion deja de concederlo sin ningun job.
        await Task.Delay(2500);
        var after = await EvaluateAsync(scope, membershipId, ProductId);
        after.ShouldNotContain(Key("billing.core.manage"));
    }

    // ================================================================
    // I5: Deny vigente + rol con Allow → denegado (Deny-overrides).
    // ================================================================
    [Fact]
    public async Task I5VigentDenyBeatsRoleAllow()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var membershipId = Guid.NewGuid();

        var role = Role.CreateCustom(CompanyA, RoleName.Create("Operador")!, DateTimeOffset.UtcNow);
        role.AddPermission(Key("licenses.core.activate"), DateTimeOffset.UtcNow);
        await scope.Roles.AddAsync(role);
        await SaveAsync(scope);

        await scope.Assignments.AddAsync(MembershipProductRole.Assign(
            membershipId, CompanyA, new ProductId(ProductId), role.Id, DateTimeOffset.UtcNow));
        await SaveAsync(scope);

        var deny = MembershipPermissionOverride.Grant(
            membershipId, CompanyA, Key("licenses.core.activate"), PermissionEffect.Deny,
            Guid.NewGuid(), null, DateTimeOffset.UtcNow);
        await scope.Overrides.AddAsync(deny);
        await SaveAsync(scope);

        var effective = await EvaluateAsync(scope, membershipId, ProductId);

        effective.ShouldNotContain(Key("licenses.core.activate"));
    }

    // ================================================================
    // I6: Deny vencido + rol con Allow → permitido (el Deny caducó).
    // ================================================================
    [Fact]
    public async Task I6ExpiredDenyFallsBackToRoleAllow()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var membershipId = Guid.NewGuid();

        var role = Role.CreateCustom(CompanyA, RoleName.Create("Operador")!, DateTimeOffset.UtcNow);
        role.AddPermission(Key("licenses.core.activate"), DateTimeOffset.UtcNow);
        await scope.Roles.AddAsync(role);
        await SaveAsync(scope);

        await scope.Assignments.AddAsync(MembershipProductRole.Assign(
            membershipId, CompanyA, new ProductId(ProductId), role.Id, DateTimeOffset.UtcNow));
        await SaveAsync(scope);

        var now = DateTimeOffset.UtcNow;
        var expiredDeny = MembershipPermissionOverride.Grant(
            membershipId, CompanyA, Key("licenses.core.activate"), PermissionEffect.Deny,
            Guid.NewGuid(), now.AddSeconds(1), now);
        await scope.Overrides.AddAsync(expiredDeny);
        await SaveAsync(scope);

        await Task.Delay(1500);

        var effective = await EvaluateAsync(scope, membershipId, ProductId);

        effective.ShouldContain(Key("licenses.core.activate"));
    }

    // ================================================================
    // I7: cambio de plan que retira capacidad → el permiso desaparece de los
    //     efectivos en la siguiente evaluación.
    // ================================================================
    [Fact]
    public async Task I7PlanChangeRemovesCapabilityFromEffectivePermissions()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var membershipId = Guid.NewGuid();

        var role = Role.CreateCustom(CompanyA, RoleName.Create("Operador")!, DateTimeOffset.UtcNow);
        role.AddPermission(Key("billing.core.manage"), DateTimeOffset.UtcNow);
        await scope.Roles.AddAsync(role);
        await SaveAsync(scope);

        await scope.Assignments.AddAsync(MembershipProductRole.Assign(
            membershipId, CompanyA, new ProductId(ProductId), role.Id, DateTimeOffset.UtcNow));
        await SaveAsync(scope);

        // Con la capacidad contratada: efectivo.
        var before = await EvaluateAsync(scope, membershipId, ProductId);
        before.ShouldContain(Key("billing.core.manage"));

        // El plan retira la capacidad (provider ahora vacio).
        var after = await EvaluateAsync(scope, membershipId, ProductId, new EmptyCapabilities());
        after.ShouldNotContain(Key("billing.core.manage"));
    }

    // ================================================================
    // I8: cambio de rol emite UserRoleChanged → evento en Outbox dentro de
    //     la misma transacción.
    // ================================================================
    [Fact]
    public async Task I8RoleChangeEmitsUserRoleChangedToOutbox()
    {
        var scope = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var role = Role.CreateStandard(RoleName.Create("Operator")!, [], DateTimeOffset.UtcNow);
        await scope.Roles.AddAsync(role);
        await SaveAsync(scope);

        var handler = new AssignMembershipProductRoleCommandHandler(
            scope.Assignments, scope.Roles, new ActiveMembershipIdentityApi(), scope.Outbox);

        // Transacción: el interceptor fija app.current_company_id (RLS) y el
        // SaveChangesAsync persiste la asignación en la misma transacción.
        await using var tx = await scope.DbContext.Database.BeginTransactionAsync();
        var result = await handler.Handle(
            new AssignMembershipProductRoleCommand(
                CompanyA, Guid.NewGuid(), ProductId, role.Id.Value, Guid.NewGuid()),
            CancellationToken.None);
        await scope.DbContext.SaveChangesAsync();
        await tx.CommitAsync();

        result.IsSuccess.ShouldBeTrue();
        scope.Outbox.Envelopes.ShouldContain(e =>
            e.EventType == "UserRoleChanged"
            && e.CompanyId == CompanyA
            && e.Payload.RootElement.GetProperty("changeType").GetString() == "RoleAssigned");
    }

    // ================================================================
    // I12: usuario de empresa A consulta roles de empresa B → 404 (aislamiento).
    // ================================================================
    [Fact]
    public async Task I12RoleOfCompanyBIsNotFoundFromCompanyA()
    {
        var scopeB = CreateScope(tenantCompanyId: CompanyB, bypassRls: true);
        var roleB = Role.CreateCustom(CompanyB, RoleName.Create("DeB")!, DateTimeOffset.UtcNow);
        await scopeB.Roles.AddAsync(roleB);
        await SaveAsync(scopeB);

        // Handler desde contexto A: el rol de B no existe (RLS + filtro EF).
        var scopeA = CreateScope(tenantCompanyId: CompanyA, bypassRls: false);
        var rolesA = new RoleRepository(scopeA.DbContext);

        var handler = new DeleteCustomRoleCommandHandler(rolesA);
        var result = await handler.Handle(
            new DeleteCustomRoleCommand(CompanyA, roleB.Id.Value), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_not_found");
    }

    // ================================================================
    // I13: CMP Admin Operational intenta crear CMP Admin → 403 (solo Full).
    // ================================================================
    [Fact]
    public void I13CmpAdminOperationalCannotCreateCmpAdmin()
    {
        // La matriz del Doc 05 §3.1 excluye explícitamente la creación de admins.
        StandardRoles.CmpAdminOperationalPermissions
            .ShouldNotContain(PermissionKey.Create("cmp-platform.administrators.create")!);
        StandardRoles.CmpAdminOperationalPermissions
            .ShouldNotContain(PermissionKey.Create("cmp-platform.administrators.revoke")!);

        // Solo CMP Admin Full la posee.
        StandardRoles.CmpAdminFullExclusivePermissions
            .ShouldContain(PermissionKey.Create("cmp-platform.administrators.create")!);
    }

    // ================================================================
    // I14: Privacy Administrator intenta operar facturación → 403 (sin bypass).
    // ================================================================
    [Fact]
    public void I14PrivacyAdministratorHasNoBillingAccess()
    {
        StandardRoles.PrivacyAdministratorPermissions
            .ShouldNotContain(PermissionKey.Create("cmp-platform.invoices.manage-pending")!);
        StandardRoles.PrivacyAdministratorPermissions
            .ShouldNotContain(PermissionKey.Create("cmp-platform.payments.register")!);
        StandardRoles.PrivacyAdministratorPermissions
            .ShouldNotContain(PermissionKey.Create("cmp-platform.invoices.void-paid")!);
    }

    private sealed class TestOutboxWriter : IOutboxWriter
    {
        public List<IntegrationEventEnvelope> Envelopes { get; } = [];

        public Task EnqueueAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default)
        {
            Envelopes.Add(envelope);
            return Task.CompletedTask;
        }
    }

    /// <summary>Fake de IIdentityApi: la membresía de prueba siempre está activa.</summary>
    private sealed class ActiveMembershipIdentityApi : IIdentityApi
    {
        public Task<IdentitySummaryDto?> GetByIdAsync(Guid userId, CancellationToken ct = default) => Task.FromResult<IdentitySummaryDto?>(null);

        public Task<MembershipStatusDto> GetMembershipStatusAsync(Guid userId, Guid companyId, CancellationToken ct = default)
            => Task.FromResult(new MembershipStatusDto(Guid.NewGuid(), "Active"));

        public Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MembershipDto>>([]);

        public Task<bool> EmailExistsAsync(byte[] emailHash, CancellationToken ct = default) => Task.FromResult(false);

        public Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default) => Task.FromResult((0, 0));

        public Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult(0);
    }
}
