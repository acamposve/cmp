using Cmp.Modules.Notifications.Domain;
using Cmp.Modules.Notifications.PublicApi;

namespace Cmp.Modules.Notifications.Application;

/// <summary>
/// Implementación del contrato público (Doc 15 §6.1). Delega en los servicios del
/// módulo; las transaccionales críticas jamás consultan preferencias (Doc 15 §5.1).
/// </summary>
public sealed class NotificationsApi(
    NotificationService notifications,
    NotificationPreferenceService preferenceService) : PublicApi.INotificationsApi
{
    public async Task SendTransactionalAsync(TransactionalNotification notification, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // Doc 15 §5.1 regla 1: si la solicitud no trae destinatario explícito
        // (invitación), el motor resuelve a TODOS los Company Administrators activos.
        await notifications.SendTransactionalAsync(
            notification.CompanyId,
            notification.RecipientUserId == Guid.Empty ? null : notification.RecipientUserId,
            notification.NotificationType,
            notification.Subject,
            notification.Body,
            notification.RelatedEntityId,
            correlationId: null,
            ct);
    }

    public async Task<bool> SendOperationalAsync(OperationalNotification notification, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var message = await notifications.SendOperationalAsync(
            notification.RecipientAdminUserId,
            notification.NotificationType,
            notification.Channel,
            notification.Subject,
            notification.Body,
            notification.CompanyId,
            notification.CorrelationId,
            ct);

        return message is not null;
    }

    public async Task<IReadOnlyList<NotificationPreferenceDto>> GetPreferencesAsync(
        Guid adminUserId, CancellationToken ct = default)
    {
        var list = await preferenceService.ListAsync(adminUserId, ct);
        return list
            .Select(p => new NotificationPreferenceDto(
                p.AdminUserId, p.NotificationType, p.Channel.ToString(), p.Enabled))
            .ToList();
    }

    public async Task UpdatePreferenceAsync(
        Guid adminUserId, string notificationType, string channel, bool enabled, CancellationToken ct = default)
        => await preferenceService.UpdateAsync(adminUserId, notificationType, channel, enabled, adminUserId, ct);
}
