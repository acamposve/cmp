using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Application.Handlers;
using Cmp.Modules.Authorization.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Authorization.Tests;

/// <summary>
/// Pruebas de cobertura para handlers restantes: UpdateCustomRole, ListRoles,
/// GetEffectivePermissions y Evaluate del resolver (Doc 05 §5.1, §5.2).
/// </summary>
public sealed class AuthorizationCoverageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static PermissionKey Key(string value) => PermissionKey.Create(value)!;

    private sealed class FixedCapabilities(IReadOnlySet<PermissionKey> capabilities) : IContractedCapabilitiesProvider
    {
        public Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
            Guid companyId, Guid productId, CancellationToken ct = default)
            => Task.FromResult(capabilities);
    }

    // ================================================================
    // UpdateCustomRoleCommandHandler.
    // ================================================================
    [Fact]
    public async Task UpdateCustomRoleReplacesPermissions()
    {
        var companyId = Guid.NewGuid();
        var role = Role.CreateCustom(companyId, RoleName.Create("Auditor")!, Now);
        role.AddPermission(PermissionKey.Create("licenses.core.view")!, Now);

        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);
        var capabilities = new FixedCapabilities(
            new HashSet<PermissionKey> { Key("licenses.core.view"), Key("licenses.core.edit") });

        var handler = new UpdateCustomRoleCommandHandler(roles, capabilities);
        var result = await handler.Handle(
            new UpdateCustomRoleCommand(companyId, role.Id.Value, "Auditor Pro", ["licenses.core.edit"]),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        role.Permissions.ShouldHaveSingleItem();
        role.Permissions.Single().Permission.Value.ShouldBe("licenses.core.edit");
    }

    [Fact]
    public async Task UpdateCustomRoleOfAnotherCompanyIsNotFound()
    {
        var role = Role.CreateCustom(Guid.NewGuid(), RoleName.Create("Otro")!, Now);
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);

        var handler = new UpdateCustomRoleCommandHandler(roles, new FixedCapabilities(new HashSet<PermissionKey>()));
        var result = await handler.Handle(
            new UpdateCustomRoleCommand(Guid.NewGuid(), role.Id.Value, "X", []), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_not_found");
    }

    [Fact]
    public async Task UpdateStandardRoleIsForbidden()
    {
        var role = Role.CreateStandard(RoleName.Create("Viewer")!, [], Now);
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);

        var handler = new UpdateCustomRoleCommandHandler(roles, new FixedCapabilities(new HashSet<PermissionKey>()));
        var result = await handler.Handle(
            new UpdateCustomRoleCommand(Guid.NewGuid(), role.Id.Value, "X", []), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_standard_immutable");
    }

    [Fact]
    public async Task UpdateCustomRoleRejectsUncontractedPermission()
    {
        var companyId = Guid.NewGuid();
        var role = Role.CreateCustom(companyId, RoleName.Create("Auditor")!, Now);
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);

        var handler = new UpdateCustomRoleCommandHandler(roles, new FixedCapabilities(new HashSet<PermissionKey>()));
        var result = await handler.Handle(
            new UpdateCustomRoleCommand(companyId, role.Id.Value, "Auditor", ["premium.core.use"]), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("permission_not_contracted");
    }

    [Fact]
    public async Task UpdateCustomRoleRejectsInvalidName()
    {
        var companyId = Guid.NewGuid();
        var role = Role.CreateCustom(companyId, RoleName.Create("Auditor")!, Now);
        var roles = Substitute.For<IRoleRepository>();
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);

        var handler = new UpdateCustomRoleCommandHandler(roles, new FixedCapabilities(new HashSet<PermissionKey>()));
        var result = await handler.Handle(
            new UpdateCustomRoleCommand(companyId, role.Id.Value, "   ", []), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_name_invalid");
    }

    // ================================================================
    // ListRolesQueryHandler.
    // ================================================================
    [Fact]
    public async Task ListRolesReturnsSummaries()
    {
        var companyId = Guid.NewGuid();
        var standard = Role.CreateStandard(
            RoleName.Create("Viewer")!, [PermissionKey.Create("products.core.view")!], Now);
        var custom = Role.CreateCustom(companyId, RoleName.Create("Auditor")!, Now);
        custom.AddPermission(PermissionKey.Create("licenses.core.view")!, Now);

        var roles = Substitute.For<IRoleRepository>();
        roles.ListForCompanyAsync(companyId, Arg.Any<CancellationToken>())
            .Returns(new[] { standard, custom });

        var handler = new ListRolesQueryHandler(roles);
        var result = await handler.Handle(new ListRolesQuery(companyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Count.ShouldBe(2);
        result.Value.ShouldContain(r => r.IsStandard && r.Name == "Viewer");
        result.Value.ShouldContain(r => !r.IsStandard && r.Name == "Auditor" && r.Permissions.Count == 1);
    }

    // ================================================================
    // GetEffectivePermissionsQueryHandler + Evaluate del resolver.
    // ================================================================
    [Fact]
    public async Task GetEffectivePermissionsDelegatesToEvaluationService()
    {
        var effective = new HashSet<PermissionKey> { Key("licenses.core.view") };
        var evaluation = Substitute.For<IAuthorizationEvaluationService>();
        evaluation.GetEffectivePermissionsAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(effective);

        var handler = new GetEffectivePermissionsQueryHandler(evaluation);
        var result = await handler.Handle(
            new GetEffectivePermissionsQuery(Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldContain(Key("licenses.core.view"));
    }

    // ================================================================
    // Evaluate: motivos de denegación (Doc 05 §5.1).
    // ================================================================
    [Fact]
    public void EvaluateReturnsDeniedByOverride()
    {
        var permission = Key("licenses.core.activate");
        var rolePermissions = new HashSet<PermissionKey> { permission };
        var contracted = new HashSet<PermissionKey> { permission };
        var overrides = new[]
        {
            MembershipPermissionOverride.Grant(
                Guid.NewGuid(), Guid.NewGuid(), permission, PermissionEffect.Deny, Guid.NewGuid(), null, Now)
        };

        var (isAllowed, reason) = EffectivePermissionResolver.Evaluate(
            permission, rolePermissions, overrides, contracted, Now);

        isAllowed.ShouldBeFalse();
        reason.ShouldBe("denied_by_override");
    }

    [Fact]
    public void EvaluateReturnsNotGranted()
    {
        var permission = Key("licenses.core.activate");
        var (isAllowed, reason) = EffectivePermissionResolver.Evaluate(
            permission, new HashSet<PermissionKey>(), [], new HashSet<PermissionKey> { permission }, Now);

        isAllowed.ShouldBeFalse();
        reason.ShouldBe("not_granted");
    }

    [Fact]
    public void EvaluateReturnsCapabilityNotContracted()
    {
        var permission = Key("licenses.core.activate");
        var rolePermissions = new HashSet<PermissionKey> { permission };
        var (isAllowed, reason) = EffectivePermissionResolver.Evaluate(
            permission, rolePermissions, [], new HashSet<PermissionKey>(), Now);

        isAllowed.ShouldBeFalse();
        reason.ShouldBe("capability_not_contracted");
    }

    [Fact]
    public void EvaluateAllowsWhenAllConditionsMet()
    {
        var permission = Key("licenses.core.activate");
        var rolePermissions = new HashSet<PermissionKey> { permission };
        var contracted = new HashSet<PermissionKey> { permission };

        var (isAllowed, reason) = EffectivePermissionResolver.Evaluate(
            permission, rolePermissions, [], contracted, Now);

        isAllowed.ShouldBeTrue();
        reason.ShouldBeNull();
    }

    [Fact]
    public void EvaluateAllowsViaVigentAllowOverride()
    {
        var permission = Key("billing.core.register-payment");
        var contracted = new HashSet<PermissionKey> { permission };
        var overrides = new[]
        {
            MembershipPermissionOverride.Grant(
                Guid.NewGuid(), Guid.NewGuid(), permission, PermissionEffect.Allow, Guid.NewGuid(), null, Now)
        };

        var (isAllowed, reason) = EffectivePermissionResolver.Evaluate(
            permission, new HashSet<PermissionKey>(), overrides, contracted, Now);

        isAllowed.ShouldBeTrue();
        reason.ShouldBeNull();
    }
}
