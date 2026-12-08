using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Override de permiso individual permanente/temporal (Doc 05 §2.1, §7.5).
/// Soporta Deny-overrides: un Deny vigente nunca puede ser anulado por un Allow.
/// </summary>
public sealed class MembershipPermissionOverride : Entity<MembershipPermissionOverrideId>, ITenantEntity
{
    /// <summary>Membresía (referencia lógica a cmp_identity.company_memberships).</summary>
    public Guid MembershipId { get; private set; }

    public Guid CompanyId { get; private set; }

    public PermissionKey Permission { get; private set; } = null!;

    public PermissionEffect Effect { get; private set; }

    /// <summary>NULL = permanente; temporal = con vencimiento (UTC estricto, constitution §23.5).</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>Usuario que otorgó el override (referencia lógica a cmp_identity.users).</summary>
    public Guid GrantedByUserId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private MembershipPermissionOverride()
        : base(default)
    {
        Permission = null!;
    }

    /// <summary>Única vía de creación de un override (Doc 05 §7.5).</summary>
    public static MembershipPermissionOverride Grant(
        Guid membershipId,
        Guid companyId,
        PermissionKey permission,
        PermissionEffect effect,
        Guid grantedByUserId,
        DateTimeOffset? expiresAt,
        DateTimeOffset createdAt)
        => new(membershipId, companyId, permission, effect, grantedByUserId, expiresAt, createdAt);

    internal MembershipPermissionOverride(
        Guid membershipId,
        Guid companyId,
        PermissionKey permission,
        PermissionEffect effect,
        Guid grantedByUserId,
        DateTimeOffset? expiresAt,
        DateTimeOffset createdAt)
        : base(MembershipPermissionOverrideId.New())
    {
        // Nota: expires_at en el pasado se permite (útil para importación/auditoría);
        // la vigencia se evalúa en runtime con IsVigent(now) — Doc 05 §2.2 invariante 2.

        MembershipId = membershipId;
        CompanyId = companyId;
        Permission = permission;
        Effect = effect;
        GrantedByUserId = grantedByUserId;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
    }

    /// <summary>
    /// Vigencia con borde inclusivo: cuando ExpiresAt == now, deja de estar vigente
    /// inmediatamente (Doc 05 §2.1). La evaluación filtra por vigencia en el momento
    /// de la consulta: no se requiere job de limpieza (invariante 2, Doc 05 §2.2).
    /// </summary>
    public bool IsVigent(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now;

    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }
}
