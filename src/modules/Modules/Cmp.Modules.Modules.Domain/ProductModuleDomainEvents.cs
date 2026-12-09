using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Modules.Domain;

/// <summary>
/// Eventos de dominio del catálogo de módulos (Doc 06 §3.3). Todo cambio de
/// catálogo se traduce a <c>ProductModuleChanged</c> en el Transactional Outbox.
/// </summary>
public sealed record ModuleRegisteredDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, Guid ModuleId, string ModuleCode) : IDomainEvent;

public sealed record ModuleDeprecatedDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, Guid ModuleId, string Reason) : IDomainEvent;

public sealed record ModuleRetiredDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, Guid ModuleId, string Reason) : IDomainEvent;
