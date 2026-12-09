using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Identificador fuerte de la entrega webhook (UUID v7, constitution §24.1).
/// </summary>
public sealed record WebhookDeliveryId(Guid Value)
{
    public static WebhookDeliveryId New() => new(Guid.CreateVersion7());
    public static WebhookDeliveryId From(Guid value) => new(value);
}

/// <summary>
/// Entrega webhook individual: una rama del fan-out (Doc 10 §5.2.1). Cada par
/// (outbox_message, subscription) tiene su propio estado, next_attempt_at,
/// historial de intentos y transición a Dead Letter. El fallo de una rama nunca
/// bloquea a las demás.
/// </summary>
public sealed class WebhookDelivery : AggregateRoot<WebhookDeliveryId>
{
    /// <summary>Intentos máximos del canal estándar (Doc 10 §5.4: 6 reintentos + inicial).</summary>
    public const int NormalMaxAttempts = 8;

    /// <summary>Intentos máximos del canal Push Revocation (Doc 10 §5.2: 12 intentos rápidos).</summary>
    public const int HighPriorityMaxAttempts = 12;

    private WebhookDelivery() : base(default!) { } // EF

    private WebhookDelivery(WebhookDeliveryId id) : base(id) { }

    /// <summary>Evento que se entrega (idempotencia por eventId, Doc 10 §5.1).</summary>
    public Guid EventId { get; private set; }

    /// <summary>Suscripción destino de esta rama del fan-out.</summary>
    public Guid SubscriptionId { get; private set; }

    /// <summary>Empresa del evento (para contexto RLS del Worker, Doc 03 §4.3).</summary>
    public Guid? CompanyId { get; private set; }

    /// <summary>Canal de entrega heredado del sobre (Doc 10 §5.2).</summary>
    public EventPriority Priority { get; private set; } = EventPriority.Normal;

    /// <summary>Intentos realizados.</summary>
    public int AttemptCount { get; private set; }

    /// <summary>8 para Normal, 12 para HighPriorityRevocation (Doc 10 §5.4).</summary>
    public int MaxAttempts { get; private set; } = NormalMaxAttempts;

    /// <summary>Momento del próximo intento (UTC); persistido (Doc 10 §5.4 regla 2).</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>Estado de la entrega (Doc 10 §5.3).</summary>
    public DeliveryStatus Status { get; private set; } = DeliveryStatus.Pending;

    /// <summary>Último código HTTP recibido (telemetría sin payload, Doc 10 §5.1 regla 7).</summary>
    public int? LastHttpStatus { get; private set; }

    /// <summary>Último código de error (timeout, conexión, DNS); nunca el payload.</summary>
    public string? LastErrorCode { get; private set; }

    /// <summary>ACK 2xx confirmado (UTC).</summary>
    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>Creación de la entrega (UTC).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Crea la rama de entrega para un par (evento, suscripción) del fan-out
    /// (Doc 10 §5.2.1). MaxAttempts según el canal (Doc 10 §5.4).
    /// </summary>
    public static WebhookDelivery Create(
        Guid eventId, Guid subscriptionId, Guid? companyId,
        EventPriority priority, DateTimeOffset nowUtc)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("El eventId es obligatorio.", nameof(eventId));
        }

        if (subscriptionId == Guid.Empty)
        {
            throw new ArgumentException("El subscriptionId es obligatorio.", nameof(subscriptionId));
        }

        return new WebhookDelivery(WebhookDeliveryId.New())
        {
            EventId = eventId,
            SubscriptionId = subscriptionId,
            CompanyId = companyId,
            Priority = priority,
            AttemptCount = 0,
            MaxAttempts = priority == EventPriority.HighPriorityRevocation
                ? HighPriorityMaxAttempts
                : NormalMaxAttempts,
            NextAttemptAt = nowUtc,
            Status = DeliveryStatus.Pending,
            CreatedAt = nowUtc,
        };
    }

    /// <summary>Marca la entrega como reclamada por un Worker (HTTP en vuelo).</summary>
    public void MarkInFlight()
    {
        if (Status is not (DeliveryStatus.Pending or DeliveryStatus.DeadLettered))
        {
            throw new InvalidOperationException(
                $"Solo una entrega Pending/DeadLettered puede pasar a InFlight (estado actual: {Status}).");
        }

        Status = DeliveryStatus.InFlight;
        AttemptCount++;
    }

    /// <summary>ACK 2xx dentro de la ventana (Doc 10 §5.3): entrega confirmada.</summary>
    public void MarkDelivered(DateTimeOffset nowUtc)
    {
        Status = DeliveryStatus.Delivered;
        LastHttpStatus = null;
        LastErrorCode = null;
        DeliveredAt = nowUtc;
    }

    /// <summary>
    /// Registra un fallo transitorio y programa el reintento con backoff + jitter
    /// (Doc 10 §5.4). Si se agotan los intentos, la entrega pasa a Dead Letter.
    /// </summary>
    public void MarkTransientFailure(
        int? httpStatus, string? errorCode, DateTimeOffset nowUtc, double jitterFactor)
    {
        LastHttpStatus = httpStatus;
        LastErrorCode = errorCode;

        if (AttemptCount >= MaxAttempts)
        {
            Status = DeliveryStatus.DeadLettered;
            return;
        }

        var delay = RetryBackoffPolicy.NextDelay(Priority, AttemptCount, jitterFactor: jitterFactor);
        NextAttemptAt = nowUtc + delay;
        Status = DeliveryStatus.Pending;
    }

    /// <summary>
    /// Registra un fallo permanente (400/401/403/404/410): Dead Letter directa en el
    /// primer intento, sin reintentar indefinidamente (Doc 10 §5.3, constitution §19.4).
    /// </summary>
    public void MarkPermanentFailure(int? httpStatus, string? errorCode)
    {
        LastHttpStatus = httpStatus;
        LastErrorCode = errorCode;
        Status = DeliveryStatus.DeadLettered;
    }

    /// <summary>
    /// Reprocesamiento manual de Dead Letter (Doc 10 §5.5): vuelve a Pending con un
    /// intento nuevo, conservando eventId (idempotencia) y occurredAt del evento.
    /// </summary>
    public void Requeue(DateTimeOffset nowUtc)
    {
        Status = DeliveryStatus.Pending;
        NextAttemptAt = nowUtc;
        LastHttpStatus = null;
        LastErrorCode = null;
        DeliveredAt = null;
    }
}
