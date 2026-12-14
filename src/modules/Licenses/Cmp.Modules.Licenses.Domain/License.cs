using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Licenses.Domain;

/// <summary>
/// Agregado License (Doc 07 §2.2, constitution §8.2): derecho de uso de un producto
/// por una empresa, derivado de una suscripción pagada. Multi-tenant
/// (<see cref="ITenantEntity"/>, RLS por company_id). Sin trials gratuitos
/// (constitution §8.2): toda licencia nace Active con pago confirmado.
/// </summary>
public sealed class License : AggregateRoot<LicenseId>, ITenantEntity
{
    public Guid CompanyId { get; private set; }
    public Guid SubscriptionId { get; private set; }
    public Guid ProductId { get; private set; }
    public LicenseStatus Status { get; private set; }
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset? SuspendedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? SuspensionReason { get; private set; }

    /// <summary>Implementación de ITenantEntity: permite a CmpDbContextBase asignar
    /// el CompanyId del contexto en entidades nuevas sin exponer un setter público.</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    private License(LicenseId id) : base(id)
    {
    }

    /// <summary>
    /// Emite la licencia activa (constitution §8.2: contratación + período + factura
    /// + confirmación de pago ya verificados por la Application). Sin trials (§8.2).
    /// </summary>
    public static License Activate(
        Guid companyId,
        Guid subscriptionId,
        Guid productId,
        DateTimeOffset issuedAtUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La empresa es obligatoria (Doc 03 §4.1).", nameof(companyId));
        }

        if (subscriptionId == Guid.Empty)
        {
            throw new ArgumentException("La suscripción que sustenta la licencia es obligatoria.", nameof(subscriptionId));
        }

        var license = new License(LicenseId.New())
        {
            CompanyId = companyId,
            SubscriptionId = subscriptionId,
            ProductId = productId,
            Status = LicenseStatus.Active,
            IssuedAt = issuedAtUtc,
        };

        license.AddDomainEvent(new LicenseActivatedDomainEvent(
            Guid.CreateVersion7(), issuedAtUtc, companyId, license.Id.Value, subscriptionId, productId));

        return license;
    }

    /// <summary>
    /// Suspensión por mora confirmada (constitution §10.2): emite
    /// <see cref="LicenseSuspendedDomainEvent"/> que la Application encola en el
    /// Outbox con prioridad <see cref="EventPriority.HighPriorityRevocation"/>
    /// (Push Revocation, constitution §11.8).
    /// </summary>
    public void Suspend(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la suspensión es obligatorio (constitution §10.2).", nameof(reason));
        }

        if (Status != LicenseStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo una licencia Active puede suspenderse. Estado actual: {Status}.");
        }

        Status = LicenseStatus.Suspended;
        SuspendedAt = now;
        SuspensionReason = reason.Trim();

        AddDomainEvent(new LicenseSuspendedDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, SubscriptionId, ProductId, reason.Trim()));
    }

    /// <summary>Reactivación tras regularizar la mora (constitution §10.3): solo
    /// licencias Suspended; una licencia Revoked es definitiva.</summary>
    public void Reactivate(DateTimeOffset now)
    {
        if (Status != LicenseStatus.Suspended)
        {
            throw new InvalidOperationException(
                $"Solo una licencia Suspended puede reactivarse. Estado actual: {Status}.");
        }

        Status = LicenseStatus.Active;
        SuspendedAt = null;
        SuspensionReason = null;

        AddDomainEvent(new LicenseReactivatedDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, SubscriptionId));
    }

    /// <summary>
    /// Corte por expiración (Doc 07 §3.2 paso 3): la gracia de la suscripción
    /// venció sin pago. La licencia pasa a <c>Expired</c> (terminal) y la
    /// Application encola <c>LicenseSuspended</c> (Push Revocation, §11.8) para
    /// que el producto corte el acceso. Sin extensión gratuita de cobertura.
    /// </summary>
    public void Expire(DateTimeOffset now)
    {
        if (Status is LicenseStatus.Expired or LicenseStatus.Revoked)
        {
            throw new InvalidOperationException(
                $"Solo una licencia Active o Suspended puede expirar. Estado actual: {Status}.");
        }

        Status = LicenseStatus.Expired;
        SuspendedAt = now;
        SuspensionReason = "grace_period_expired";

        AddDomainEvent(new LicenseExpiredDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, SubscriptionId, ProductId));
    }

    /// <summary>
    /// Revocación definitiva (constitution §11.8): terminal; emite evento para
    /// Push Revocation inmediata del lease activo.
    /// </summary>
    public void Revoke(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la revocación es obligatorio.", nameof(reason));
        }

        if (Status == LicenseStatus.Revoked)
        {
            throw new InvalidOperationException("La licencia ya está revocada (irreversible).");
        }

        Status = LicenseStatus.Revoked;
        RevokedAt = now;

        AddDomainEvent(new LicenseRevokedDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, SubscriptionId, ProductId, reason.Trim()));
    }
}
