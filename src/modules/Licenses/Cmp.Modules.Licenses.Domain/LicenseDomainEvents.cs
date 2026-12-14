using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Licenses.Domain;

/// <summary>Activación de licencia por pago confirmado (constitution §8.2, Doc 07 §6.2).</summary>
public sealed record LicenseActivatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid LicenseId,
    Guid SubscriptionId,
    Guid ProductId) : IDomainEvent;

/// <summary>
/// Suspensión de licencia (constitution §10.2, §11.8): viaja por el Outbox con
/// prioridad <see cref="EventPriority.HighPriorityRevocation"/> (Push Revocation,
/// Doc 10 §2.2) para que los productos invaliden el lease activo antes de que
/// expiren las 72 h.
/// </summary>
public sealed record LicenseSuspendedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid LicenseId,
    Guid SubscriptionId,
    Guid ProductId,
    string Reason) : IDomainEvent;

/// <summary>Reactivación de licencia tras regularizar la mora (constitution §10.3).</summary>
public sealed record LicenseReactivatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid LicenseId,
    Guid SubscriptionId) : IDomainEvent;

/// <summary>Corte por expiración (Doc 07 §3.2 paso 3): gracia de la suscripción
/// vencida sin pago. La licencia pasa a Expired (terminal) y el producto corta el
/// acceso vía Push Revocation. Sin extensión gratuita de cobertura (§8.3).</summary>
public sealed record LicenseExpiredDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid LicenseId,
    Guid SubscriptionId,
    Guid ProductId) : IDomainEvent;

/// <summary>Revocación definitiva de la licencia (constitution §11.8 Push Revocation).</summary>
public sealed record LicenseRevokedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid CompanyId,
    Guid LicenseId,
    Guid SubscriptionId,
    Guid ProductId,
    string Reason) : IDomainEvent;
