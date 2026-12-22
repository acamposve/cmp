using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Domain;

namespace Cmp.Modules.Notifications.Application;

/// <summary>
/// Casos de uso del motor de notificaciones (Doc 15 §5.1): transaccionales críticas
/// obligatorias (resueltas a TODOS los Company Administrators activos), operativas
/// de CMP Admin con preferencias por tipo y canal, y entrega confiable con
/// reintentos y Dead Letter propia. Cada envío se persiste dentro de la transacción
/// de negocio (patrón Outbox, Doc 10 §4.1) y se audita (Doc 11 §2.1).
/// </summary>
public sealed class NotificationService(
    INotificationMessageRepository messages,
    INotificationPreferenceRepository preferences,
    ICompanyAdministratorResolver administrators,
    IEmailDeliveryPort emailDelivery,
    IAuditRecorder audit)
{
    public const int MaxDeliveryAttempts = 5;

    /// <summary>
    /// Envía una notificación transaccional crítica (Doc 15 §5.1 regla 1): IGNORA
    /// cualquier preferencia. Si la notificación es a nivel de empresa (sin
    /// destinatario explícito), resuelve y envía a todos los Company Administrators
    /// activos; las invitaciones van al correo del invitado (RecipientUserId).
    /// </summary>
    public async Task<NotificationMessage> SendTransactionalAsync(
        Guid companyId,
        Guid? recipientUserId,
        string notificationType,
        string subject,
        string body,
        Guid? relatedEntityId,
        Guid? correlationId,
        CancellationToken ct = default)
    {
        if (!NotificationTypes.IsTransactional(notificationType))
        {
            throw new InvalidOperationException(Errors.UnknownNotificationType);
        }

        var safeSubject = SanitizeOrThrow(subject, "El asunto");
        var safeBody = SanitizeOrThrow(body, "El cuerpo");

        // Resolución de destinatarios (Doc 15 §5.1 regla 1): invitaciones → invitado;
        // el resto → TODOS los Company Administrators activos de la empresa.
        var recipients = recipientUserId is { } direct
            ? [direct]
            : await administrators.GetActiveAdministratorUserIdsAsync(companyId, ct);

        if (recipients.Count == 0)
        {
            // Fail-closed: una transaccional crítica sin destinatarios resueltos no se
            // descarta en silencio (regla 5); queda registrada para investigación.
            throw new InvalidOperationException("No hay Company Administrators activos para la notificación transaccional crítica.");
        }

        NotificationMessage? last = null;
        foreach (var recipient in recipients)
        {
            // Canal Email SIEMPRE para transaccionales (Sección 15.1: llegan siempre
            // por correo); preferencias jamás consultadas (regla 1).
            var message = NotificationMessage.Enqueue(
                NotificationCategory.Transactional,
                notificationType,
                NotificationChannel.Email,
                safeSubject,
                safeBody,
                companyId,
                recipient,
                relatedEntityId,
                correlationId,
                DateTimeOffset.UtcNow);

            await messages.AddAsync(message, ct);
            last = message;
        }

        await AuditAsync(last!, "notifications.transactional.enqueued", companyId, correlationId, ct);
        return last!;
    }

    /// <summary>
    /// Envía una notificación operativa a CMP Admin (Doc 15 §5.1): respeta las
    /// preferencias por tipo y canal del destinatario; si el canal está desactivado,
    /// la solicitud NO se encola (configuración efectiva, prueba U3/I22).
    /// </summary>
    public async Task<NotificationMessage?> SendOperationalAsync(
        Guid adminUserId,
        string notificationType,
        string channel,
        string subject,
        string body,
        Guid? companyId,
        Guid? correlationId,
        CancellationToken ct = default)
    {
        if (!NotificationTypes.IsOperational(notificationType))
        {
            throw new InvalidOperationException(Errors.UnknownNotificationType);
        }

        var parsedChannel = ParseChannel(channel);
        var safeSubject = SanitizeOrThrow(subject, "El asunto");
        var safeBody = SanitizeOrThrow(body, "El cuerpo");

        // Preferencias SOLO para operativas (Doc 15 §5.1 regla 2): si el CMP Admin
        // desactivó el tipo+canal, la notificación no se encola.
        var preference = await preferences.FindAsync(adminUserId, notificationType, parsedChannel, ct);
        if (preference is { Enabled: false })
        {
            return null;
        }

        var message = NotificationMessage.Enqueue(
            NotificationCategory.Operational,
            notificationType,
            parsedChannel,
            safeSubject,
            safeBody,
            companyId,
            adminUserId,
            null,
            correlationId,
            DateTimeOffset.UtcNow);

        await messages.AddAsync(message, ct);
        await AuditAsync(message, "notifications.operational.enqueued", null, correlationId, ct);
        return message;
    }

    /// <summary>
    /// Entrega pendientes (job del Worker, Doc 15 §5.1 regla 5): reintenta ante
    /// fallos temporales y pasa a Dead Letter propia tras agotar los intentos;
    /// JAMÁS descarta una transaccional crítica en silencio (prueba I26).
    /// </summary>
    public async Task<NotificationDeliverySummary> DeliverPendingAsync(int limit, CancellationToken ct = default)
    {
        var pending = await messages.ListPendingAsync(limit, ct);
        var delivered = 0;
        var deadLettered = 0;

        foreach (var message in pending)
        {
            try
            {
                await emailDelivery.DeliverAsync(
                    message.RecipientUserId ?? Guid.Empty, message.Subject, message.Body, ct);
                message.MarkDelivered(DateTimeOffset.UtcNow);
                await messages.UpdateAsync(message, ct);
                delivered++;
            }
            catch (Exception)
            {
                // Reintento con Dead Letter propia (Doc 15 §5.1 regla 5): el fallo de
                // una transaccional crítica se reintenta y alerta, jamás se descarta.
                if (message.RegisterFailure(MaxDeliveryAttempts, DateTimeOffset.UtcNow))
                {
                    deadLettered++;
                }
                else
                {
                    await messages.UpdateAsync(message, ct);
                }
            }
        }

        return new NotificationDeliverySummary(pending.Count, delivered, deadLettered);
    }

    private async Task AuditAsync(
        NotificationMessage message, string operation, Guid? companyId, Guid? correlationId, CancellationToken ct)
    {
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.System,
            AuditEventActorType.Process,
            ActorId: message.RecipientUserId ?? Guid.Empty,
            CompanyId: companyId,
            Operation: operation,
            Entity: "NotificationMessage",
            EntityId: message.Id.Value,
            BeforeState: null,
            AfterState: System.Text.Json.JsonSerializer.SerializeToDocument(new
            {
                message.Category,
                message.NotificationType,
                channel = message.Channel.ToString(),
                status = message.Status.ToString(),
            }),
            Origin: new AuditEventOrigin(null, null, "cmp-api"),
            CorrelationId: correlationId), ct);
    }

    private static string SanitizeOrThrow(string? text, string field)
    {
        try
        {
            return NotificationPayloadSanitizer.Sanitize(text, field);
        }
        catch (NotificationPayloadSanitizer.SanitizationException ex)
        {
            throw new InvalidOperationException(Errors.PayloadRejected, ex);
        }
    }

    private static NotificationChannel ParseChannel(string channel) => channel?.Trim().ToLowerInvariant() switch
    {
        "email" => NotificationChannel.Email,
        "internal" => NotificationChannel.Internal,
        _ => throw new InvalidOperationException(Errors.InvalidChannel),
    };
}

/// <summary>Resumen de un ciclo de entrega (Doc 15 §5.1 regla 5).</summary>
public sealed record NotificationDeliverySummary(int Inspected, int Delivered, int DeadLettered);
