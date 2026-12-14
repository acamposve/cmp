using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Subscriptions.Domain;

/// <summary>Evento de dominio: nueva suscripción registrada (Doc 07 §6.2).</summary>
public sealed record SubscriptionRegisteredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    Guid ProductId,
    string BillingCycle) : IDomainEvent;

/// <summary>Renovación de período pagado (constitution §8.3, Doc 07 §6.2).</summary>
public sealed record SubscriptionRenewedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    Guid ProductId,
    DateTimeOffset NewPeriodEnd) : IDomainEvent;

/// <summary>Entrada en período de gracia (constitution §8.3): la suscripción sigue
/// accesible; no suspende licencias (invariante crítico Doc 07 §2.2).</summary>
public sealed record SubscriptionGracePeriodEnteredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    DateTimeOffset GracePeriodEndsAt) : IDomainEvent;

/// <summary>Suspensión por mora confirmada desde BillingDocuments (constitution §10.2).</summary>
public sealed record SubscriptionSuspendedForDelinquencyDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    string Reason) : IDomainEvent;

/// <summary>Reactivación tras regularizar la mora (constitution §10.3).</summary>
public sealed record SubscriptionReactivatedFromDelinquencyDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId) : IDomainEvent;

/// <summary>Cancelación explícita (exclusiva de CMP Admin, constitution §8.4).</summary>
public sealed record SubscriptionCancelledDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    string Reason) : IDomainEvent;

/// <summary>Corte por expiración (Doc 07 §3.2 paso 3): gracia vencida sin pago.
/// Dispara LicenseSuspended (Push Revocation) y el cierre del acceso del producto.</summary>
public sealed record SubscriptionExpiredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    DateTimeOffset CoverageEndedAt) : IDomainEvent;

/// <summary>Solicitud de renovación anticipada (Doc 07 §3.2 paso 1, constitution
/// §8.3): emitida dentro de la ventana de 15 días para que BillingDocuments
/// registre la factura de renovación (W3-T4). Idempotente por período.</summary>
public sealed record SubscriptionRenewalRequestedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    Guid ProductId,
    DateTimeOffset PeriodEnd) : IDomainEvent;

/// <summary>Cambio de alcance contratado (cupo, módulos, capacidades).</summary>
public sealed record SubscriptionScopeUpdatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid SubscriptionId,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys) : IDomainEvent;
