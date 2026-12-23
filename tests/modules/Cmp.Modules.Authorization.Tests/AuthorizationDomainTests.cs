using Cmp.Modules.Authorization.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Authorization.Tests;

/// <summary>
/// Pruebas de dominio: PermissionKey (formato canónico), Role (estándar vs
/// personalizado, inmutabilidad de estándar) y matriz de roles (Doc 05 §3).
/// </summary>
public sealed class AuthorizationDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    // ================================================================
    // PermissionKey: formato canónico <product>.<module>.<action>.
    // ================================================================
    [Fact]
    public void PermissionKeyAcceptsCanonicalFormat()
    {
        var key = PermissionKey.Create("licenses.core.activate");
        key.ShouldNotBeNull();
        key!.ProductCode.ShouldBe("licenses");
        key.ModuleCode.ShouldBe("core");
        key.Action.ShouldBe("activate");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("noaction")]
    [InlineData("two.segments")]
    [InlineData("UPPER.case.key")]
    [InlineData("product..action")]
    [InlineData("product.mod.Action!")]
    public void PermissionKeyRejectsNonCanonicalFormat(string value)
    {
        PermissionKey.Create(value).ShouldBeNull();
    }

    [Fact]
    public void PermissionKeyEqualityIsValueBased()
    {
        var a = PermissionKey.Create("licenses.core.activate")!;
        var b = PermissionKey.Create("licenses.core.activate")!;
        var c = PermissionKey.Create("licenses.core.view")!;

        a.ShouldBe(b);
        a.ShouldNotBe(c);
        a.GetHashCode().ShouldBe(b.GetHashCode());
        a.ShouldNotBe(c);
    }

    // ================================================================
    // Role: estándar (company_id NULL) vs personalizado (NOT NULL).
    // ================================================================
    [Fact]
    public void StandardRoleIsSharedAndReadOnly()
    {
        var role = Role.CreateStandard(
            RoleName.Create("Viewer")!,
            [PermissionKey.Create("products.core.view")!],
            Now);

        role.IsStandard.ShouldBeTrue();
        role.CompanyId.ShouldBeNull();

        var result = role.AddPermission(PermissionKey.Create("products.core.edit")!, Now);
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("role_standard_immutable");
    }

    [Fact]
    public void CustomRoleBelongsToCompanyAndAcceptsPermissions()
    {
        var companyId = Guid.NewGuid();
        var role = Role.CreateCustom(companyId, RoleName.Create("Auditor")!, Now);

        role.IsStandard.ShouldBeFalse();
        role.CompanyId.ShouldBe(companyId);

        role.AddPermission(PermissionKey.Create("licenses.core.view")!, Now);
        role.AddPermission(PermissionKey.Create("licenses.core.view")!, Now); // duplicado

        role.Permissions.ShouldHaveSingleItem();
    }

    [Fact]
    public void CustomRoleRemovePermission()
    {
        var role = Role.CreateCustom(Guid.NewGuid(), RoleName.Create("Auditor")!, Now);
        var key = PermissionKey.Create("licenses.core.view")!;
        role.AddPermission(key, Now);

        role.RemovePermission(key);
        role.Permissions.ShouldBeEmpty();

        var missing = role.RemovePermission(PermissionKey.Create("other.mod.action")!);
        missing.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void CreateCustomRequiresCompany()
    {
        Should.Throw<ArgumentException>(() => Role.CreateCustom(Guid.Empty, RoleName.Create("X")!, Now));
    }

    // ================================================================
    // MembershipPermissionOverride: expires_at en el pasado se permite
    // (la vigencia se evalúa en runtime, Doc 05 §2.2 invariante 2).
    // ================================================================
    [Fact]
    public void OverrideAcceptsPastExpirationButIsNotVigent()
    {
        var overrideEntity = MembershipPermissionOverride.Grant(
            Guid.NewGuid(), Guid.NewGuid(),
            PermissionKey.Create("a.b.c")!, PermissionEffect.Deny,
            Guid.NewGuid(), Now.AddMinutes(-5), Now);

        overrideEntity.IsVigent(Now).ShouldBeFalse();
    }

    // ================================================================
    // Matriz de roles estándar (Doc 05 §3.1): exclusiones explícitas.
    // ================================================================
    [Fact]
    public void CmpAdminOperationalExcludesFullExclusivePermissions()
    {
        foreach (var exclusive in StandardRoles.CmpAdminFullExclusivePermissions)
        {
            StandardRoles.CmpAdminOperationalPermissions.ShouldNotContain(exclusive);
        }
    }

    [Fact]
    public void PrivacyAdministratorHasNoCommercialBypass()
    {
        // Sin facturación ni gestión comercial (Doc 05 §3.1, §16.3).
        StandardRoles.PrivacyAdministratorPermissions.ShouldNotContain(
            PermissionKey.Create("cmp-platform.invoices.manage-pending")!);
        StandardRoles.PrivacyAdministratorPermissions.ShouldNotContain(
            PermissionKey.Create("cmp-platform.subscriptions.manage")!);
        StandardRoles.PrivacyAdministratorPermissions.ShouldNotContain(
            PermissionKey.Create("cmp-platform.administrators.create")!);

        // Solo privacidad.
        StandardRoles.PrivacyAdministratorPermissions.ShouldContain(
            PermissionKey.Create("cmp-platform.privacy.crypto-shredding")!);
    }

    [Fact]
    public void CompanyAdministratorUsesPlatformProductKeys()
    {
        foreach (var permission in StandardRoles.CompanyAdministratorPermissions)
        {
            permission.ProductCode.ShouldBe("cmp-platform");
        }
    }
    // ================================================================
    // W4-T7b: solo CMP Admin Full activa el contexto de plataforma.
    // ================================================================
    [Theory]
    [InlineData("CMP Admin Full", true)]
    [InlineData("CMP Admin Operational", false)]
    [InlineData("Privacy Administrator", false)]
    [InlineData("Company Administrator", false)]
    [InlineData("cmp-admin-full", false)]
    [InlineData("cmp admin full", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyCmpAdminFullActivatesPlatformContext(string? role, bool expected)
    {
        StandardRoles.ActivatesPlatformContext(role).ShouldBe(expected);
    }

    [Fact]
    public void PlatformRolesSetContainsTheThreePlatformRoles()
    {
        StandardRoles.PlatformAdminRoles.ShouldBe(
            [StandardRoles.CmpAdminFull, StandardRoles.CmpAdminOperational, StandardRoles.PrivacyAdministrator],
            ignoreOrder: true);
    }
}
