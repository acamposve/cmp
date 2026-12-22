using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Domain;

namespace Cmp.Modules.Notifications.Application;

/// <summary>
/// Gestión de preferencias operativas de CMP Admin (Doc 15 §5.1 regla 2, §6.2):
/// la configuración por tipo y canal aplica EXCLUSIVAMENTE a notificaciones
/// operativas. Un intento de desactivar un tipo transaccional se rechaza (400,
/// Doc 15 §6.2) y queda auditado.
/// </summary>
public sealed class NotificationPreferenceService(
    INotificationPreferenceRepository preferences,
    IAuditRecorder audit)
{
    /// <summary>Preferencias operativas del CMP Admin (Doc 15 §6.2 GET).</summary>
    public async Task<IReadOnlyList<NotificationPreference>> ListAsync(Guid adminUserId, CancellationToken ct = default)
        => await preferences.ListByAdminAsync(adminUserId, ct);

    /// <summary>
    /// Actualiza (o crea) la preferencia por tipo y canal. Rechaza tipos
    /// transaccionales con <see cref="Errors.OnlyOperationalConfigurable"/> (400).
    /// </summary>
    public async Task<NotificationPreference> UpdateAsync(
        Guid adminUserId, string notificationType, string channel, bool enabled, Guid actorId, CancellationToken ct = default)
    {
        if (!NotificationTypes.IsOperational(notificationType))
        {
            // Doc 15 §6.2: un intento de desactivar un tipo transaccional responde
            // 400 y queda auditado (constitution §14: intento de eludir obligatoriedad).
            await audit.RecordAsync(new AuditEntryDraft(
                AuditEventCategory.System,
                AuditEventActorType.User,
                adminUserId,
                CompanyId: null,
                Operation: "notifications.preference.rejected",
                Entity: "NotificationPreference",
                EntityId: Guid.CreateVersion7(),
                BeforeState: null,
                AfterState: System.Text.Json.JsonSerializer.SerializeToDocument(new
                {
                    notificationType,
                    channel,
                    reason = "transactional-not-configurable",
                }),
                Origin: new AuditEventOrigin(null, null, "cmp-api"),
                CorrelationId: null), ct);

            throw new InvalidOperationException(Errors.OnlyOperationalConfigurable);
        }

        var parsedChannel = ParseChannel(channel);
        var existing = await preferences.FindAsync(adminUserId, notificationType, parsedChannel, ct);
        if (existing is null)
        {
            var created = NotificationPreference.Create(adminUserId, notificationType, parsedChannel, enabled, DateTimeOffset.UtcNow);
            await preferences.AddAsync(created, ct);
            return created;
        }

        existing.SetEnabled(enabled, DateTimeOffset.UtcNow);
        await preferences.UpdateAsync(existing, ct);
        return existing;
    }

    private static NotificationChannel ParseChannel(string channel) => channel?.Trim().ToLowerInvariant() switch
    {
        "email" => NotificationChannel.Email,
        "internal" => NotificationChannel.Internal,
        _ => throw new InvalidOperationException(Errors.InvalidChannel),
    };
}
