using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Entidad hija del agregado GlobalUser (Doc 04 §2.1, Doc 02 §3.2): membresía de
/// un usuario en una empresa. CompanyId es una referencia LÓGICA a cmp_companies
/// (sin FK física entre esquemas, Playbook §1 regla 4). Es multi-tenant
/// (ITenantEntity): RLS estricto en PostgreSQL.
/// </summary>
public sealed class CompanyMembership : Entity<MembershipId>, ITenantEntity
{
    /// <summary>Empresa propietaria de la membresía (discriminador RLS).</summary>
    public Guid CompanyId { get; private set; }

    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    public UserId UserId { get; private set; }

    public MembershipStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? SuspendedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private CompanyMembership()
        : base(default)
    {
        UserId = default;
    }

    internal CompanyMembership(MembershipId id, UserId userId, Guid companyId)
        : base(id)
    {
        UserId = userId;
        CompanyId = companyId;
        Status = MembershipStatus.Active;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Suspensión temporal: solo desde Active (Doc 04 §2.1).</summary>
    public void Suspend(string reason, DateTimeOffset occurredAtUtc)
    {
        if (Status != MembershipStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo una membresía Active puede suspenderse. Estado actual: {Status}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de suspensión es obligatorio.", nameof(reason));
        }

        Status = MembershipStatus.Suspended;
        SuspendedAt = occurredAtUtc;
    }

    /// <summary>Reactivación de una membresía suspendida (Doc 04 §2.1).</summary>
    public void Reactivate(DateTimeOffset occurredAtUtc)
    {
        if (Status != MembershipStatus.Suspended)
        {
            throw new InvalidOperationException(
                $"Solo una membresía Suspended puede reactivarse. Estado actual: {Status}.");
        }

        Status = MembershipStatus.Active;
        SuspendedAt = null;
    }

    /// <summary>Revocación definitiva (Doc 04 §2.1). Idempotente si ya está Revoked.</summary>
    public void Revoke(string reason, DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de revocación es obligatorio.", nameof(reason));
        }

        if (Status == MembershipStatus.Revoked)
        {
            return;
        }

        Status = MembershipStatus.Revoked;
        RevokedAt = occurredAtUtc;
    }
}
