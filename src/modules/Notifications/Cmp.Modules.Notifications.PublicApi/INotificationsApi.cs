namespace Cmp.Modules.Notifications.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Notifications (Doc 15 §6.1, Doc 01 §4.2).
/// Consumido por los módulos que disparan notificaciones transaccionales críticas
/// (Identity, Billing, Companies) y por la operación (alertas, Doc 15 §4.3).
/// </summary>
public interface INotificationsApi
{
    /// <summary>Envía una notificación transaccional crítica (obligatoria y no
    /// desactivable, Doc 15 §5.1). Para notificaciones a nivel de empresa, el motor
    /// resuelve y envía a TODOS los Company Administrators activos de la CompanyId;
    /// las invitaciones van al correo del invitado. La solicitud de envío se persiste
    /// dentro de la transacción de negocio (patrón Outbox, Doc 10 §4.1) y se entrega
    /// con reintentos ante fallos temporales del proveedor SMTP.</summary>
    Task SendTransactionalAsync(TransactionalNotification notification, CancellationToken ct = default);

    /// <summary>Envía una notificación operativa a CMP Admin (respeta preferencias
    /// por tipo y canal, Doc 15 §5.1). La solicitud de envío se persiste dentro de
    /// la transacción de negocio (patrón Outbox) con reintentos ante fallos SMTP.
    /// Devuelve false si la preferencia del canal la tiene desactivada.</summary>
    Task<bool> SendOperationalAsync(OperationalNotification notification, CancellationToken ct = default);

    /// <summary>Preferencias de notificaciones operativas de un usuario CMP Admin.</summary>
    Task<IReadOnlyList<NotificationPreferenceDto>> GetPreferencesAsync(Guid adminUserId, CancellationToken ct = default);

    /// <summary>Actualiza preferencias por tipo y canal (solo notificaciones operativas).</summary>
    Task UpdatePreferenceAsync(Guid adminUserId, string notificationType, string channel, bool enabled, CancellationToken ct = default);
}

/// <summary>Solicitud de notificación transaccional crítica (Doc 15 §6.1).</summary>
public sealed record TransactionalNotification(
    Guid CompanyId, Guid RecipientUserId, string NotificationType,
    string Subject, string Body, Guid? RelatedEntityId);

/// <summary>Solicitud de notificación operativa a CMP Admin (Doc 15 §6.1).
/// RecipientAdminUserId: CMP Admin destinatario (las operativas son internas).</summary>
public sealed record OperationalNotification(
    string NotificationType, string Channel, string Subject, string Body,
    Guid? CompanyId, Guid? CorrelationId, Guid RecipientAdminUserId);

/// <summary>Preferencia de notificaciones operativas de un usuario CMP Admin (Doc 15 §6.1).</summary>
public sealed record NotificationPreferenceDto(
    Guid AdminUserId, string NotificationType, string Channel, bool Enabled);
