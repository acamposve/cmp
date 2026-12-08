using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Domain;
using MediatR;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Desactiva un Principal Global (Doc 04 §2.1, prueba I9): baja lógica, revocación
/// de sesiones y membresías, y emisión de UserDeactivated vía Transactional
/// Outbox dentro de la misma transacción (Doc 04 §5.4). Payload sin PII.
/// </summary>
public sealed class DeactivateUserCommandHandler(
    IGlobalUserRepository users,
    IOutboxWriter outbox)
    : ICommandHandler<DeactivateUserCommand>
{
    public async Task<Result> Handle(DeactivateUserCommand command, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(command.UserId), cancellationToken);
        if (user is null)
        {
            return Result.Failure(Error.NotFound(
                "Identity.User.NotFound", "No existe un usuario con ese identificador."));
        }

        user.Deactivate(command.Reason, DateTimeOffset.UtcNow);

        await users.UpdateAsync(user, cancellationToken);

        // Integration Event sin PII directa (Doc 04 §5.4, schema UserDeactivated.v1.json).
        var payload = System.Text.Json.JsonSerializer.SerializeToDocument(new
        {
            userId = user.Id.Value,
            deactivatedAt = DateTimeOffset.UtcNow.ToString("O"),
            reason = command.Reason.Trim()
        });

        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            Guid.CreateVersion7(),
            EventType: "UserDeactivated",
            OccurredAtUtc: DateTimeOffset.UtcNow,
            CompanyId: null,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: payload), cancellationToken);

        return Result.Success();
    }
}
