using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Notifications.Domain;

/// <summary>Identificador fuerte de notificación (UUID v7, Doc 15 §5.1).</summary>
public sealed record NotificationId
{
    public Guid Value { get; }

    private NotificationId(Guid value)
    {
        Value = value;
    }

    public static NotificationId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de notificación no puede ser vacío.", nameof(value));
        }

        return new NotificationId(value);
    }

    public static NotificationId New() => From(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}

/// <summary>Categoría de la notificación (Doc 15 §5.1): reglas opuestas.</summary>
public enum NotificationCategory
{
    /// <summary>Transaccional crítica: obligatoria y no desactivable (Sección 15.1).</summary>
    Transactional,

    /// <summary>Operativa de CMP Admin: configurable por tipo y canal (Sección 15.1).</summary>
    Operational,
}

/// <summary>Canales de entrega (Doc 15 §5.1).</summary>
public enum NotificationChannel
{
    /// <summary>Correo electrónico (transaccionales críticas: SIEMPRE).</summary>
    Email,

    /// <summary>Notificación interna de la plataforma.</summary>
    Internal,
}

/// <summary>Estado de entrega de la solicitud de notificación (Doc 15 §5.1 regla 5).</summary>
public enum NotificationDeliveryStatus
{
    /// <summary>Encolada, pendiente de entrega por el Worker.</summary>
    Pending,

    /// <summary>Entregada al canal (correo generado en el momento del envío).</summary>
    Sent,

    /// <summary>Agotados los reintentos: Dead Letter propia (Doc 15 §5.1 regla 5).</summary>
    DeadLettered,
}

/// <summary>
/// Catálogo canónico de tipos de notificación (Doc 15 §5.1). Las claves son estables:
/// las preferencias por tipo y canal solo aplican a las OPERATIVAS.
/// </summary>
public static class NotificationTypes
{
    // ==== Transaccionales críticas (obligatorias y no desactivables, Sección 15.1) ====

    public const string UserInvitation = "UserInvitation";
    public const string InvoiceDueSoon = "InvoiceDueSoon";
    public const string InvoiceOverdue = "InvoiceOverdue";
    public const string SuspensionImminent = "SuspensionImminent";
    public const string SuspensionExecuted = "SuspensionExecuted";
    public const string Reactivation = "Reactivation";
    public const string UserQuotaExceeded = "UserQuotaExceeded";

    // ==== Operativas de CMP Admin (configurables por tipo y canal) ====

    public const string InvoiceOverdueSummary = "InvoiceOverdueSummary";
    public const string DelinquencySummary = "DelinquencySummary";
    public const string UserQuotaSummary = "UserQuotaSummary";
    public const string Renewals = "Renewals";
    public const string ImportErrors = "ImportErrors";
    public const string EventDeliveryFailures = "EventDeliveryFailures";
    public const string SecurityAlerts = "SecurityAlerts";

    /// <summary>Tipos transaccionales críticos: jamás desactivables por preferencias.</summary>
    public static readonly IReadOnlySet<string> TransactionalTypes = new HashSet<string>
    {
        UserInvitation,
        InvoiceDueSoon,
        InvoiceOverdue,
        SuspensionImminent,
        SuspensionExecuted,
        Reactivation,
        UserQuotaExceeded,
    };

    /// <summary>Tipos operativos (configurables por tipo y canal, Sección 15.1).</summary>
    public static readonly IReadOnlySet<string> OperationalTypes = new HashSet<string>
    {
        InvoiceOverdueSummary,
        DelinquencySummary,
        UserQuotaSummary,
        Renewals,
        ImportErrors,
        EventDeliveryFailures,
        SecurityAlerts,
    };

    /// <summary>Indica si el tipo es transaccional crítico (no desactivable).</summary>
    public static bool IsTransactional(string notificationType) => TransactionalTypes.Contains(notificationType);

    /// <summary>Indica si el tipo es operativo de CMP Admin (configurable).</summary>
    public static bool IsOperational(string notificationType) => OperationalTypes.Contains(notificationType);
}

/// <summary>
/// Solicitud de envío de una notificación (Doc 15 §5.1 regla 5): se persiste dentro
/// de la transacción de negocio (patrón Outbox, Doc 10 §4.1) y se entrega con
/// reintentos ante fallos temporales. El contenido se genera en el momento del
/// envío; los registros referencian destinatarios por UUID v7, jamás por correo
/// en claro (constitution §14: sin PII en el cuerpo de logs ni en la persistencia).
/// </summary>
public sealed class NotificationMessage : AggregateRoot<NotificationId>
{
    public NotificationCategory Category { get; private set; }

    public string NotificationType { get; private set; } = string.Empty;

    public NotificationChannel Channel { get; private set; }

    /// <summary>Empresa destino (notificaciones a nivel de empresa); nulo en globales.</summary>
    public Guid? CompanyId { get; private set; }

    /// <summary>Destinatario resuelto por UUID v7 (jamás correo en claro, Doc 15 §5.1 regla 6).</summary>
    public Guid? RecipientUserId { get; private set; }

    public string Subject { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public Guid? RelatedEntityId { get; private set; }

    public Guid? CorrelationId { get; private set; }

    public NotificationDeliveryStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private NotificationMessage() : base(default!) { }

    private NotificationMessage(NotificationId id) : base(id) { }

    public static NotificationMessage Enqueue(
        NotificationCategory category,
        string notificationType,
        NotificationChannel channel,
        string subject,
        string body,
        Guid? companyId,
        Guid? recipientUserId,
        Guid? relatedEntityId,
        Guid? correlationId,
        DateTimeOffset occurredAtUtc)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("El asunto de la notificación es obligatorio.", nameof(subject));
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ArgumentException("El cuerpo de la notificación es obligatorio.", nameof(body));
        }

        return new NotificationMessage(NotificationId.New())
        {
            Category = category,
            NotificationType = notificationType,
            Channel = channel,
            CompanyId = companyId,
            RecipientUserId = recipientUserId,
            Subject = subject.Trim(),
            Body = body.Trim(),
            CorrelationId = correlationId,
            Status = NotificationDeliveryStatus.Pending,
            CreatedAt = occurredAtUtc,
        };
    }

    /// <summary>Marca la entrega exitosa (idempotente: una sola marca Sent).</summary>
    public void MarkDelivered(DateTimeOffset deliveredAtUtc)
    {
        if (Status == NotificationDeliveryStatus.DeadLettered)
        {
            throw new InvalidOperationException("No se puede entregar una notificación en Dead Letter.");
        }

        Status = NotificationDeliveryStatus.Sent;
        Attempts++;
        DeliveredAt = deliveredAtUtc;
    }

    /// <summary>
    /// Registra un intento fallido. Devuelve true si la notificación pasa a Dead
    /// Letter (reintentos agotados, Doc 15 §5.1 regla 5: jamás descartada en silencio).
    /// </summary>
    public bool RegisterFailure(int maxAttempts, DateTimeOffset occurredAtUtc)
    {
        Attempts++;
        if (Attempts >= maxAttempts)
        {
            Status = NotificationDeliveryStatus.DeadLettered;
            return true;
        }

        return false;
    }
}
