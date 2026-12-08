using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Companies.Domain;

/// <summary>Evento de dominio: empresa registrada (Doc 03 §2.1).</summary>
public sealed record CompanyCreatedDomainEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid CompanyId) : IDomainEvent;

/// <summary>Evento de dominio: empresa suspendida por mora (Doc 03 §2.1).</summary>
public sealed record CompanySuspendedDomainEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid CompanyId, string Reason, Guid CorrelationId) : IDomainEvent;

/// <summary>Evento de dominio: empresa reactivada tras regularizar mora (Doc 03 §2.1).</summary>
public sealed record CompanyReactivatedDomainEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid CompanyId) : IDomainEvent;

/// <summary>Evento de dominio: baja lógica administrativa (Doc 03 §2.1).</summary>
public sealed record CompanyDeactivatedDomainEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid CompanyId, string Reason) : IDomainEvent;
