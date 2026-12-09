using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Eventos de dominio del ciclo de aprobación de capacidades (Doc 06 §4.1).
/// Cada decisión (aprobación/rechazo) se audita con motivo (Doc 06 §4.1 regla 2).
/// </summary>
public sealed record CapabilityRegisteredDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, Guid CapabilityId, string CapabilityKey) : IDomainEvent;

public sealed record CapabilityApprovedDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, Guid CapabilityId, Guid ReviewedByAdminId) : IDomainEvent;

public sealed record CapabilityRejectedDomainEvent(
    Guid EventId, DateTimeOffset OccurredAtUtc, Guid ProductId, Guid CapabilityId, Guid ReviewedByAdminId, string Reason) : IDomainEvent;
