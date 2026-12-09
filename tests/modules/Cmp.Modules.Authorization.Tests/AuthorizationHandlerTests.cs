using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Application.Handlers;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Identity.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Authorization.Tests;

/// <summary>
/// Pruebas de handlers de Application: techo del plan en creación/edición de
/// roles, emisión de UserRoleChanged vía Outbox (Doc 05 §4.3, §5.3).
/// </summary>
public sealed class AuthorizationHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>IIdentityApi sustituto: la membresía de prueba siempre está activa.</summary>
    private readonly IIdentityApi identityApi = CreateIdentityApi();

    private static IIdentityApi CreateIdentityApi()
    {
        var api = Substitute.For<IIdentityApi>();
        api.GetMembershipStatusAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new MembershipStatusDto(Guid.NewGuid(), "Active"));
        return api;
    }

    private static PermissionKey Key(string value) => PermissionKey.Create(value)!;

    private sealed class FixedCapabilities(IReadOnlySet<PermissionKey> capabilities) : IContractedCapabilitiesProvider
    {
        public Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
            Guid companyId, Guid productId, CancellationToken ct = default)
            => Task.FromResult(capabilities);
    }

    // ================================================================
    // Techo del plan en creación de roles personalizados (U9 del Doc 05).
    // ================================================================
    [Fact]
    public async Task CreateCustomRoleRejectsPermissionOutsidePlanCeiling()
    {
        var roles = Substitute.For<IRoleRepository>();
        var capabilities = new FixedCapabilities(
            new HashSet<PermissionKey> { Key("licenses.core.view") });

        var handler = new CreateCustomRoleCommandHandler(roles, capabilities);
        var result = await handler.Handle(
            new CreateCustomRoleCommand(Guid.NewGuid(), "Auditor", ["premium.feature.use"]),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("permission_not_contracted");
        await roles.DidNotReceive().AddAsync(Arg.Any<Role>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateCustomRoleRejectsInvalidPermissionKeyFormat()
    {
        var roles = Substitute.For<IRoleRepository>();
        var capabilities = new FixedCapabilities(new HashSet<PermissionKey>());

        var handler = new CreateCustomRoleCommandHandler(roles, capabilities);
        var result = await handler.Handle(
            new CreateCustomRoleCommand(Guid.NewGuid(), "Auditor", ["not-canonical"]),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("permission_key_invalid");
    }

    [Fact]
    public async Task CreateCustomRoleRejectsDuplicatedName()
    {
        var roles = Substitute.For<IRoleRepository>();
        roles.FindByNameAsync(Arg.Any<Guid?>(), Arg.Any<RoleName>(), Arg.Any<CancellationToken>())
            .Returns(Role.CreateCustom(Guid.NewGuid(), RoleName.Create("Auditor")!, Now));
        var capabilities = new FixedCapabilities(
            new HashSet<PermissionKey> { Key("licenses.core.view") });

        var handler = new CreateCustomRoleCommandHandler(roles, capabilities);
        var result = await handler.Handle(
            new CreateCustomRoleCommand(Guid.NewGuid(), "Auditor", ["licenses.core.view"]),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_name_duplicated");
    }

    [Fact]
    public async Task CreateCustomRoleSuccessAddsPermissions()
    {
        var roles = Substitute.For<IRoleRepository>();
        var capabilities = new FixedCapabilities(
            new HashSet<PermissionKey> { Key("licenses.core.view"), Key("licenses.core.edit") });

        var handler = new CreateCustomRoleCommandHandler(roles, capabilities);
        var result = await handler.Handle(
            new CreateCustomRoleCommand(Guid.NewGuid(), "Auditor", ["licenses.core.view", "licenses.core.edit"]),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await roles.Received(1).AddAsync(
            Arg.Is<Role>(r => r.Permissions.Count == 2), Arg.Any<CancellationToken>());
    }

    // ================================================================
    // Asignación de rol por producto: emite UserRoleChanged (Doc 05 §4.3).
    // ================================================================
    [Fact]
    public async Task AssignMembershipProductRoleEmitsUserRoleChanged()
    {
        var companyId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var role = Role.CreateStandard(RoleName.Create("Operator")!, [], Now);

        var assignments = Substitute.For<IMembershipProductRoleRepository>();
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new AssignMembershipProductRoleCommandHandler(assignments, roles, identityApi, outbox);
        var result = await handler.Handle(
            new AssignMembershipProductRoleCommand(companyId, membershipId, productId, role.Id.Value, Guid.NewGuid()),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();

        await outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e =>
                e.EventType == "UserRoleChanged"
                && e.CompanyId == companyId
                && e.ProductId == productId
                && e.Priority == EventPriority.Normal
                && e.Payload.RootElement.GetProperty("changeType").GetString() == "RoleAssigned"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AssignRoleFromAnotherCompanyIsNotFound()
    {
        var assignments = Substitute.For<IMembershipProductRoleRepository>();
        var roles = Substitute.For<IRoleRepository>();
        var customRole = Role.CreateCustom(Guid.NewGuid(), RoleName.Create("Otro")!, Now);
        roles.GetByIdAsync(customRole.Id, Arg.Any<CancellationToken>()).Returns(customRole);
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new AssignMembershipProductRoleCommandHandler(assignments, roles, identityApi, outbox);
        var result = await handler.Handle(
            new AssignMembershipProductRoleCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), customRole.Id.Value, Guid.NewGuid()),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_not_found");
    }

    // ================================================================
    // Overrides: techo del plan para Allow; UserRoleChanged en alta/revocación.
    // ================================================================
    [Fact]
    public async Task AddAllowOverrideOutsideCeilingIsRejected()
    {
        var overrides = Substitute.For<IMembershipPermissionOverrideRepository>();
        var capabilities = new FixedCapabilities(new HashSet<PermissionKey> { Key("licenses.core.view") });
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new AddPermissionOverrideCommandHandler(overrides, capabilities, identityApi, outbox);
        var result = await handler.Handle(
            new AddPermissionOverrideCommand(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "premium.feature.use", "Allow", null, Guid.NewGuid()),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("permission_not_contracted");
    }

    [Fact]
    public async Task AddDenyOverrideDoesNotRequireContractedCapability()
    {
        // Un Deny no amplía capacidades: no necesita estar contratado (Doc 05 §7.5).
        var overrides = Substitute.For<IMembershipPermissionOverrideRepository>();
        var capabilities = new FixedCapabilities(new HashSet<PermissionKey>());
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new AddPermissionOverrideCommandHandler(overrides, capabilities, identityApi, outbox);
        var result = await handler.Handle(
            new AddPermissionOverrideCommand(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "premium.feature.use", "Deny", null, Guid.NewGuid()),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e =>
                e.EventType == "UserRoleChanged"
                && e.Payload.RootElement.GetProperty("changeType").GetString() == "OverrideAdded"
                && e.Payload.RootElement.GetProperty("effect").GetString() == "Deny"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddOverrideRejectsInvalidEffect()
    {
        var overrides = Substitute.For<IMembershipPermissionOverrideRepository>();
        var capabilities = new FixedCapabilities(new HashSet<PermissionKey>());
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new AddPermissionOverrideCommandHandler(overrides, capabilities, identityApi, outbox);
        var result = await handler.Handle(
            new AddPermissionOverrideCommand(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "a.b.c", "Maybe", null, Guid.NewGuid()),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("override_effect_invalid");
    }

    [Fact]
    public async Task RevokeOverrideEmitsUserRoleChanged()
    {
        var membershipId = Guid.NewGuid();
        var overrideEntity = MembershipPermissionOverride.Grant(
            membershipId, Guid.NewGuid(), Key("a.b.c"), PermissionEffect.Allow, Guid.NewGuid(), null, Now);

        var overrides = Substitute.For<IMembershipPermissionOverrideRepository>();
        overrides.GetByIdAsync(overrideEntity.Id, Arg.Any<CancellationToken>()).Returns(overrideEntity);
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new RevokePermissionOverrideCommandHandler(overrides, outbox);
        var result = await handler.Handle(
            new RevokePermissionOverrideCommand(Guid.NewGuid(), membershipId, overrideEntity.Id.Value, Guid.NewGuid()),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e =>
                e.EventType == "UserRoleChanged"
                && e.Payload.RootElement.GetProperty("changeType").GetString() == "OverrideRevoked"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RevokeOverrideOfAnotherMembershipIsNotFound()
    {
        var overrideEntity = MembershipPermissionOverride.Grant(
            Guid.NewGuid(), Guid.NewGuid(), Key("a.b.c"), PermissionEffect.Allow, Guid.NewGuid(), null, Now);

        var overrides = Substitute.For<IMembershipPermissionOverrideRepository>();
        overrides.GetByIdAsync(overrideEntity.Id, Arg.Any<CancellationToken>()).Returns(overrideEntity);
        var outbox = Substitute.For<IOutboxWriter>();

        var handler = new RevokePermissionOverrideCommandHandler(overrides, outbox);
        var result = await handler.Handle(
            new RevokePermissionOverrideCommand(Guid.NewGuid(), Guid.NewGuid(), overrideEntity.Id.Value, Guid.NewGuid()),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("override_not_found");
    }

    // ================================================================
    // Eliminación de roles: 409 con asignaciones activas (Doc 05 §5.2).
    // ================================================================
    [Fact]
    public async Task DeleteRoleWithAssignmentsIsConflict()
    {
        var role = Role.CreateCustom(Guid.NewGuid(), RoleName.Create("Auditor")!, Now);
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);
        roles.HasAssignmentsAsync(role.Id, Arg.Any<CancellationToken>()).Returns(true);

        var handler = new DeleteCustomRoleCommandHandler(roles);
        var result = await handler.Handle(
            new DeleteCustomRoleCommand(role.CompanyId!.Value, role.Id.Value), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_in_use");
    }

    [Fact]
    public async Task DeleteStandardRoleIsForbidden()
    {
        var role = Role.CreateStandard(RoleName.Create("Viewer")!, [], Now);
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);

        var handler = new DeleteCustomRoleCommandHandler(roles);
        var result = await handler.Handle(
            new DeleteCustomRoleCommand(Guid.NewGuid(), role.Id.Value), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_not_found");
    }
}
