using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Eventos de dominio del catálogo de productos (Doc 06 §3.3). Todo cambio de
/// catálogo se traduce a <c>ProductModuleChanged</c> en el Transactional Outbox
/// (Doc 10 §4.1) dentro de la misma transacción de negocio.
/// </summary>
public sealed record ProductRegisteredDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, string ProductCode) : IDomainEvent;

public sealed record ProductDeprecatedDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, string Reason) : IDomainEvent;

public sealed record ProductRetiredDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, string Reason) : IDomainEvent;
