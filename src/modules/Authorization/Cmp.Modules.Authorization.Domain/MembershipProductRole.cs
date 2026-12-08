using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Rol principal de un producto asignado a una membresía (Doc 05 §2.1, §7.4).
/// Invariante: un rol principal por producto para cada membresía — único por
/// (membership_id, product_id) — Doc 02 §3.9bis.
/// </summary>
public sealed class MembershipProductRole : Entity<MembershipProductRoleId>, ITenantEntity
{
    /// <summary>Membresía (referencia lógica a cmp_identity.company_memberships).</summary>
    public Guid MembershipId { get; private set; }

    public Guid CompanyId { get; private set; }

    /// <summary>Producto (incluye el reservado cmp-platform para Company Administrator).</summary>
    public ProductId ProductId { get; private set; }

    public RoleId RoleId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Única vía de creación: asigna el rol principal del producto (§7.4).</summary>
    public static MembershipProductRole Assign(
        Guid membershipId, Guid companyId, ProductId productId, RoleId roleId, DateTimeOffset createdAt)
        => new(membershipId, companyId, productId, roleId, createdAt);

    internal MembershipProductRole(
        Guid membershipId, Guid companyId, ProductId productId, RoleId roleId, DateTimeOffset createdAt)
        : base(MembershipProductRoleId.New())
    {
        MembershipId = membershipId;
        CompanyId = companyId;
        ProductId = productId;
        RoleId = roleId;
        CreatedAt = createdAt;
    }

    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }
}
