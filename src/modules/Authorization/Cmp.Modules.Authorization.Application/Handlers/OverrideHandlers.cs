using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application.Handlers;

/// <summary>
/// Agrega un override de permiso individual (Doc 05 §5.2, §7.5). Valida el techo
/// del plan para Allow (un Allow fuera del techo nunca sería efectivo) y emite
/// UserRoleChanged (OverrideAdded) vía Outbox.
/// </summary>
public sealed class AddPermissionOverrideCommandHandler(
    IMembershipPermissionOverrideRepository overrides,
    IContractedCapabilitiesProvider capabilities,
    IOutboxWriter outbox) : ICommandHandler<AddPermissionOverrideCommand, AddPermissionOverrideResponse>
{
    public async Task<Result<AddPermissionOverrideResponse>> Handle(AddPermissionOverrideCommand command, CancellationToken cancellationToken)
    {
        var permission = PermissionKey.Create(command.PermissionKey);
        if (permission is null)
        {
            return Result.Failure<AddPermissionOverrideResponse>(Error.Validation(
                "permission_key_invalid", "La clave de permiso no cumple el formato canónico."));
        }

        if (command.Effect is not ("Allow" or "Deny"))
        {
            return Result.Failure<AddPermissionOverrideResponse>(Error.Validation(
                "override_effect_invalid", "El efecto debe ser 'Allow' o 'Deny'."));
        }

        var now = DateTimeOffset.UtcNow;
        if (command.ExpiresAt is not null && command.ExpiresAt <= now)
        {
            return Result.Failure<AddPermissionOverrideResponse>(Error.Validation(
                "override_expires_in_past", "La expiración debe ser futura."));
        }

        // Techo del plan: un Allow fuera del techo nunca sería efectivo (invariante 3).
        if (command.Effect == "Allow")
        {
            var contracted = await capabilities.GetContractedCapabilitiesAsync(command.CompanyId, Guid.Empty, cancellationToken);
            if (!contracted.Contains(permission))
            {
                return Result.Failure<AddPermissionOverrideResponse>(Error.Validation(
                    "permission_not_contracted", "El permiso excede el techo de capacidades contratadas."));
            }
        }

        var overrideEntity = MembershipPermissionOverride.Grant(
            command.MembershipId,
            command.CompanyId,
            permission,
            Enum.Parse<PermissionEffect>(command.Effect),
            command.ActingUserId,
            command.ExpiresAt,
            now);

        await overrides.AddAsync(overrideEntity, cancellationToken);

        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "UserRoleChanged",
            OccurredAtUtc: now,
            CompanyId: command.CompanyId,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: Guid.CreateVersion7(),
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = command.CompanyId,
                userId = command.UserId,
                membershipId = command.MembershipId,
                changeType = "OverrideAdded",
                permissionKey = command.PermissionKey,
                effect = command.Effect,
                occurredAt = now
            })), cancellationToken);

        return Result.Success(new AddPermissionOverrideResponse(overrideEntity.Id.Value));
    }
}

/// <summary>
/// Revoca un override de permiso individual (Doc 05 §5.2). Emite UserRoleChanged
/// (OverrideRevoked) vía Outbox.
/// </summary>
public sealed class RevokePermissionOverrideCommandHandler(
    IMembershipPermissionOverrideRepository overrides,
    IOutboxWriter outbox) : ICommandHandler<RevokePermissionOverrideCommand>
{
    public async Task<Result> Handle(RevokePermissionOverrideCommand command, CancellationToken cancellationToken)
    {
        var overrideEntity = await overrides.GetByIdAsync(new MembershipPermissionOverrideId(command.OverrideId), cancellationToken);
        if (overrideEntity is null || overrideEntity.MembershipId != command.MembershipId)
        {
            // Anti-enumeración: override de otra membresía/empresa responde 404.
            return Result.Failure(Error.NotFound("override_not_found", "Override no encontrado."));
        }

        await overrides.RemoveAsync(overrideEntity, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            EventId: Guid.CreateVersion7(),
            EventType: "UserRoleChanged",
            OccurredAtUtc: now,
            CompanyId: command.CompanyId,
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: Guid.CreateVersion7(),
            Priority: EventPriority.Normal,
            Payload: JsonSerializer.SerializeToDocument(new
            {
                companyId = command.CompanyId,
                userId = command.ActingUserId,
                membershipId = command.MembershipId,
                changeType = "OverrideRevoked",
                permissionKey = overrideEntity.Permission.Value,
                effect = overrideEntity.Effect.ToString(),
                occurredAt = now
            })), cancellationToken);

        return Result.Success();
    }
}
