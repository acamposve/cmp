using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Subscriptions.Domain;

/// <summary>
/// Agregado Subscription (Doc 07 §2.1, constitution §8.1): contrato comercial de una
/// empresa con un producto. Multi-tenant (<see cref="ITenantEntity"/>, RLS por
/// company_id). Sin datos monetarios (constitution §2.2).
/// </summary>
/// <remarks>
/// <para><b>Invariante crítico (Doc 07 §2.2):</b> el vencimiento mensual o anual del
/// período <b>jamás</b> suspende automáticamente la suscripción ni revoca licencias;
/// la suspensión ocurre únicamente por mora confirmada desde BillingDocuments
/// (<see cref="SuspendForDelinquency"/>) o cancelación explícita (<see cref="Cancel"/>).</para>
/// </remarks>
public sealed class Subscription : AggregateRoot<SubscriptionId>, ITenantEntity
{
    private readonly List<Guid> _contractedModuleIds = [];
    private readonly List<string> _contractedCapabilityKeys = [];

    public Guid CompanyId { get; private set; }
    public Guid ProductId { get; private set; }
    public BillingCycle Cycle { get; private set; }
    public DateTimeOffset StartDate { get; private set; }
    public DateTimeOffset CurrentPeriodEnd { get; private set; }
    public int UserQuotaLimit { get; private set; }
    public IReadOnlyList<Guid> ContractedModuleIds => _contractedModuleIds.AsReadOnly();
    public IReadOnlyList<string> ContractedCapabilityKeys => _contractedCapabilityKeys.AsReadOnly();
    public SubscriptionStatus Status { get; private set; }
    public DateTimeOffset? GracePeriodEndsAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Clave de idempotencia del paso 1 del job diario (Doc 07 §3.1: job_date +
    /// subscription_id): fin de período para el que ya se solicitó la renovación
    /// anticipada. Evita duplicar el evento de renovación ante re-ejecuciones.
    /// </summary>
    public DateTimeOffset? RenewalRequestedForPeriodEnd { get; private set; }

    /// <summary>Implementación de ITenantEntity: permite a CmpDbContextBase asignar
    /// el CompanyId del contexto en entidades nuevas sin exponer un setter público.</summary>
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    private Subscription(SubscriptionId id) : base(id)
    {
    }

    /// <summary>
    /// Registra la suscripción (contratación, constitution §8.1): nace Active con
    /// período de cobertura explícito. Sin trials gratuitos (constitution §8.2).
    /// </summary>
    public static Subscription Register(
        Guid companyId,
        Guid productId,
        BillingCycle cycle,
        DateTimeOffset startDate,
        DateTimeOffset currentPeriodEnd,
        int userQuotaLimit,
        IReadOnlyList<Guid> contractedModuleIds,
        IReadOnlyList<string> contractedCapabilityKeys,
        DateTimeOffset occurredAtUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("La empresa es obligatoria (Doc 03 §4.1).", nameof(companyId));
        }

        if (productId == Guid.Empty)
        {
            throw new ArgumentException("El producto es obligatorio (Doc 07 §2.1).", nameof(productId));
        }

        if (currentPeriodEnd <= startDate)
        {
            throw new ArgumentException(
                "El fin del período debe ser posterior al inicio (Doc 07 §2.1).", nameof(currentPeriodEnd));
        }

        if (userQuotaLimit <= 0)
        {
            throw new ArgumentException(
                "El cupo de usuarios debe ser un entero positivo (constitution §7.2).", nameof(userQuotaLimit));
        }

        var subscription = new Subscription(SubscriptionId.New())
        {
            CompanyId = companyId,
            ProductId = productId,
            Cycle = cycle,
            StartDate = startDate,
            CurrentPeriodEnd = currentPeriodEnd,
            UserQuotaLimit = userQuotaLimit,
            Status = SubscriptionStatus.Active,
            CreatedAt = occurredAtUtc,
        };
        subscription._contractedModuleIds.AddRange(contractedModuleIds);
        subscription._contractedCapabilityKeys.AddRange(contractedCapabilityKeys);

        subscription.AddDomainEvent(new SubscriptionRegisteredDomainEvent(
            Guid.CreateVersion7(), occurredAtUtc, companyId, subscription.Id.Value,
            productId, cycle.ToString()));

        return subscription;
    }

    /// <summary>
    /// Renueva el período pagado (constitution §8.3): extiende la cobertura y emite
    /// <see cref="SubscriptionRenewedDomainEvent"/>. El vencimiento del período JAMÁS
    /// suspende la suscripción (invariante crítico Doc 07 §2.2): renovar es un acto
    /// de confirmación de pago, no de corte.
    /// </summary>
    public void RenewPeriod(DateTimeOffset newPeriodEnd, DateTimeOffset now)
    {
        EnsureNotCancelled("renovar");
        EnsureNotSuspended("renovar");

        if (newPeriodEnd <= CurrentPeriodEnd)
        {
            throw new ArgumentException(
                "El nuevo fin de período debe extender la cobertura actual (constitution §8.3).", nameof(newPeriodEnd));
        }

        CurrentPeriodEnd = newPeriodEnd;
        GracePeriodEndsAt = null; // El pago cierra la gracia abierta (constitution §8.3).
        if (Status == SubscriptionStatus.GracePeriod)
        {
            Status = SubscriptionStatus.Active;
        }

        AddDomainEvent(new SubscriptionRenewedDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, ProductId, newPeriodEnd));
    }

    /// <summary>
    /// Entra en período de gracia (constitution §8.3): la suscripción permanece
    /// accesible hasta <paramref name="graceEndsAt"/>; NO suspende licencias
    /// (invariante crítico Doc 07 §2.2).
    /// </summary>
    public void EnterGracePeriod(DateTimeOffset graceEndsAt, DateTimeOffset now)
    {
        if (Status != SubscriptionStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo una suscripción Active puede entrar en gracia. Estado actual: {Status}.");
        }

        if (graceEndsAt <= now)
        {
            throw new ArgumentException(
                "El fin del período de gracia debe ser futuro.", nameof(graceEndsAt));
        }

        Status = SubscriptionStatus.GracePeriod;
        GracePeriodEndsAt = graceEndsAt;

        AddDomainEvent(new SubscriptionGracePeriodEnteredDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, graceEndsAt));
    }

    /// <summary>
    /// Suspensión por mora confirmada desde BillingDocuments (constitution §10.2):
    /// única vía de suspensión junto con la cancelación explícita (Doc 07 §2.2).
    /// </summary>
    public void SuspendForDelinquency(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la suspensión por mora es obligatorio.", nameof(reason));
        }

        if (Status is SubscriptionStatus.Suspended or SubscriptionStatus.Cancelled)
        {
            throw new InvalidOperationException(
                $"Solo una suscripción Active o GracePeriod puede suspenderse por mora. Estado actual: {Status}.");
        }

        Status = SubscriptionStatus.Suspended;
        AddDomainEvent(new SubscriptionSuspendedForDelinquencyDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, reason.Trim()));
    }

    /// <summary>Reactivación tras regularizar la mora (constitution §10.3): sin
    /// extensión gratuita de períodos vencidos sin pago.</summary>
    public void ReactivateFromDelinquency(DateTimeOffset now)
    {
        if (Status != SubscriptionStatus.Suspended)
        {
            throw new InvalidOperationException(
                $"Solo una suscripción Suspended puede reactivarse desde mora. Estado actual: {Status}.");
        }

        Status = SubscriptionStatus.Active;
        AddDomainEvent(new SubscriptionReactivatedFromDelinquencyDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value));
    }

    /// <summary>
    /// Cancelación explícita (exclusiva de CMP Admin, constitution §8.4): impide
    /// futuras renovaciones pero NO acorta el período ya pagado (invariante 2, Doc 07 §2.4).
    /// </summary>
    public void Cancel(string reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo de la cancelación es obligatorio (constitution §8.4).", nameof(reason));
        }

        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidOperationException("La suscripción ya está cancelada.");
        }

        Status = SubscriptionStatus.Cancelled;
        CancelledAt = now;
        AddDomainEvent(new SubscriptionCancelledDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, reason.Trim()));
    }

    /// <summary>
    /// Registra la solicitud de renovación anticipada (Doc 07 §3.2 paso 1,
    /// constitution §8.3): marca la clave de idempotencia y emite
    /// <see cref="SubscriptionRenewalRequestedDomainEvent"/> para que
    /// BillingDocuments genere la factura de renovación (W3-T4). No extiende la
    /// cobertura: eso ocurre solo con la confirmación de pago (paso 4).
    /// </summary>
    public void RequestRenewal(DateTimeOffset now)
    {
        if (Status is SubscriptionStatus.Cancelled or SubscriptionStatus.Expired)
        {
            throw new InvalidOperationException(
                $"No se solicita renovación de una suscripción {Status} (Doc 07 §3.2 paso 1).");
        }

        if (RenewalRequestedForPeriodEnd == CurrentPeriodEnd)
        {
            return; // Idempotente: la renovación de este período ya fue solicitada.
        }

        RenewalRequestedForPeriodEnd = CurrentPeriodEnd;
        AddDomainEvent(new SubscriptionRenewalRequestedDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, ProductId, CurrentPeriodEnd));
    }

    /// <summary>
    /// Corte por expiración (Doc 07 §3.2 paso 3, constitution §8.3): la gracia
    /// venció sin pago confirmado. La suscripción pasa a <c>Expired</c> SIN
    /// extender la cobertura (jamás se otorga tiempo no pagado, §8.3). Solo
    /// procede desde Active/GracePeriod/Suspended con la cobertura vencida.
    /// </summary>
    public void Expire(DateTimeOffset now)
    {
        if (Status is SubscriptionStatus.Expired or SubscriptionStatus.Cancelled)
        {
            throw new InvalidOperationException(
                $"Solo una suscripción vigente puede expirar. Estado actual: {Status}.");
        }

        if (CurrentPeriodEnd > now)
        {
            throw new InvalidOperationException(
                "No puede expirar una suscripción con cobertura pagada vigente (constitution §8.3: sin extensión ni recorte de períodos pagados).");
        }

        Status = SubscriptionStatus.Expired;
        GracePeriodEndsAt = null;
        AddDomainEvent(new SubscriptionExpiredDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, CurrentPeriodEnd));
    }

    /// <summary>
    /// Actualiza el alcance contratado (cupo de usuarios, módulos y capacidades).
    /// La validación de capacidades Approved la realiza la Application vía IProductsApi
    /// (Doc 06 §4.3.1) antes de invocar este método.
    /// </summary>
    public void UpdateContractedScope(
        int userQuotaLimit,
        IReadOnlyList<Guid> moduleIds,
        IReadOnlyList<string> capabilityKeys,
        DateTimeOffset now)
    {
        if (userQuotaLimit <= 0)
        {
            throw new ArgumentException(
                "El cupo de usuarios debe ser un entero positivo (constitution §7.2).", nameof(userQuotaLimit));
        }

        EnsureNotCancelled("modificar el alcance");
        EnsureNotSuspended("modificar el alcance");

        UserQuotaLimit = userQuotaLimit;
        _contractedModuleIds.Clear();
        _contractedModuleIds.AddRange(moduleIds);
        _contractedCapabilityKeys.Clear();
        _contractedCapabilityKeys.AddRange(capabilityKeys);

        AddDomainEvent(new SubscriptionScopeUpdatedDomainEvent(
            Guid.CreateVersion7(), now, CompanyId, Id.Value, userQuotaLimit,
            [.. moduleIds], [.. capabilityKeys]));
    }

    private void EnsureNotCancelled(string operation)
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidOperationException(
                $"Una suscripción Cancelled no permite {operation} (constitution §8.4).");
        }
    }

    private void EnsureNotSuspended(string operation)
    {
        if (Status == SubscriptionStatus.Suspended)
        {
            throw new InvalidOperationException(
                $"Una suscripción Suspended por mora no permite {operation} hasta regularizar (constitution §10.2).");
        }
    }
}
