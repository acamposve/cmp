using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Authorization.Tests;

/// <summary>
/// Pruebas de la huella canónica de permisos efectivos (Doc 09 §5.3): asignaciones,
/// permisos de rol y overrides vigentes influyen en el digest solo cuando cambian.
/// </summary>
public sealed class EffectivePermissionsFingerprintTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid MembershipId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid AdminId = Guid.CreateVersion7();

    private static Role NewRole(params string[] permissions)
    {
        var role = Role.CreateCustom(CompanyId, RoleName.Create("Operador")!, Now);
        foreach (var permission in permissions)
        {
            role.AddPermission(PermissionKey.Create(permission)!, Now).IsSuccess.ShouldBeTrue();
        }

        role.Permissions.Count.ShouldBeGreaterThan(0);
        return role;
    }

    private static string Compute(
        Role role,
        MembershipPermissionOverride? permissionOverride = null)
    {
        var assignment = MembershipProductRole.Assign(
            MembershipId, CompanyId, new ProductId(ProductId), role.Id, Now);
        var overrides = permissionOverride is null
            ? Array.Empty<MembershipPermissionOverride>()
            : [permissionOverride];

        return EffectivePermissionsFingerprint.Compute(
            [assignment], role.Permissions.ToList(), overrides, Now);
    }

    // U11/U13: misma entrada canónica → misma huella; el orden de entrada no importa.
    [Fact]
    public void SameAuthorizationStateProducesStableFingerprint()
    {
        var role = NewRole("cmp-portal.users.view");
        var first = Compute(role);
        var second = Compute(role);

        first.ShouldBe(second);
        first.Length.ShouldBe(64);
        first.ShouldBe(first.ToLowerInvariant());
    }

    // Un cambio de permiso del rol cambia la huella.
    [Fact]
    public void RolePermissionChangeChangesFingerprint()
    {
        var role = NewRole("cmp-portal.users.view");
        var before = Compute(role);
        role.AddPermission(PermissionKey.Create("cmp-portal.users.invite")!, Now).IsSuccess.ShouldBeTrue();

        Compute(role).ShouldNotBe(before);
    }

    // Un override vigente cambia la huella; uno expirado no (IsVigent).
    [Fact]
    public void OnlyVigentOverridesChangeFingerprint()
    {
        var role = NewRole("cmp-portal.users.view");
        var before = Compute(role);

        var expired = MembershipPermissionOverride.Grant(
            MembershipId, CompanyId, PermissionKey.Create("cmp-portal.users.edit")!,
            PermissionEffect.Allow, AdminId, Now, Now);
        Compute(role, expired).ShouldBe(before);

        var vigent = MembershipPermissionOverride.Grant(
            MembershipId, CompanyId, PermissionKey.Create("cmp-portal.users.edit")!,
            PermissionEffect.Deny, AdminId, Now.AddHours(1), Now);
        Compute(role, vigent).ShouldNotBe(before);
    }
}
