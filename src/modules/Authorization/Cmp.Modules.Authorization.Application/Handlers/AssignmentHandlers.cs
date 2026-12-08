using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application.Handlers;

/// <summary>
/// Asigna el rol principal de un producto a una membresía (Doc 05 §7.4).
/// Emite UserRoleChanged (change_type=RoleAssigned) vía Outbox en la misma
/// transacción (Doc 05 §4.3).
/// </summary>
public sealed class AssignMembershipProductRoleCommandHandler(
    IMembershipProductRoleRepository assignments,
    IRoleRepository roles,
    IOutboxWriter outbox) : ICommandHandler<AssignMembershipProductRoleCommand>
{
    public async Task<Result> Handle(AssignMembershipProductRoleCommand command, CancellationToken cancellationToken)
    {
        var role = await roles.GetByIdAsync(new RoleId(command.RoleId), cancellationToken);
        if (role is null)
        {
            return Result.Failure(Error.NotFound("role_not_found", "Rol no encontrado."));
        }

        // El rol debe ser visible para la empresa: estándar o personalizado propio.
        if (!role.IsStandard && role.CompanyId != command.CompanyId)
        {
            return Result.Failure(Error.NotFound("role_not_found", "Rol no encontrado."));
        }

        var now = DateTimeOffset.UtcNow;
        var productId = new ProductId(command.ProductId);

        var existing = await assignments.GetByMembershipAndProductAsync(command.MembershipId, productId, cancellationToken);
        if (existing is not null)
        {
            // Reemplazo del rol principal del producto (un rol por producto, §7.4).
            await assignments.RemoveAsync(existing, cancellationToken);
        }

        await assignments.AddAsync(
            MembershipProductRole.Assign(command.MembershipId, command.CompanyId, productId, role.Id, now),
            cancellationToken);

        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "UserRoleChanged",
            OccurredAtUtc: now,
            CompanyId: command.CompanyId,
            ProductId: command.ProductId,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: Guid.CreateVersion7(),
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = command.CompanyId,
                userId = command.ActingUserId,
                membershipId = command.MembershipId,
                changeType = "RoleAssigned",
                occurredAt = now
            })), cancellationToken);

        return Result.Success();
    }
}
