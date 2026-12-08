using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Evento de dominio ante cualquier cambio de rol, asignación u override
/// (Doc 05 §4.3, constitution §11.4). Se traduce a UserRoleChanged en Outbox.
/// </summary>
public sealed record UserRoleChangedDomainEvent(
    Guid CompanyId,
    Guid UserId,
    Guid MembershipId,
    string ChangeType,
    string? PermissionKey,
    string? Effect,
    DateTimeOffset OccurredAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.CreateVersion7();
}
