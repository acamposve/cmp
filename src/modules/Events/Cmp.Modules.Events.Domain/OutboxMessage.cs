using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Identificador fuerte del mensaje del outbox (UUID v7, constitution §24.1).
/// </summary>
public sealed record OutboxMessageId(Guid Value)
{
    public static OutboxMessageId New() => new(Guid.CreateVersion7());
    public static OutboxMessageId From(Guid value) => new(value);
}

/// <summary>
/// Mensaje del Transactional Outbox (Doc 10 §4.1): evento de integración persistido
/// en la MISMA transacción de negocio que el hecho que lo produce. Tabla global
/// (Doc 02 §3.6); el Worker lo consume con FOR UPDATE SKIP LOCKED (Doc 10 §4.2).
/// </summary>
public sealed class OutboxMessage : AggregateRoot<OutboxMessageId>
{
    private OutboxMessage() : base(default!) { } // EF

    private OutboxMessage(OutboxMessageId id) : base(id) { }

    /// <summary>UUID v7 del evento; clave de idempotencia universal (Doc 10 §2.2).</summary>
    public Guid EventId => Id.Value;

    /// <summary>Tipo canónico, p. ej. "LicenseSuspended" (Doc 10 §2.3).</summary>
    public string EventType { get; private set; } = string.Empty;

    /// <summary>Momento del hecho de negocio UTC; inmutable ante reintentos (Doc 10 §4.1 regla 3).</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Empresa afectada; nulo para eventos globales de catálogo.</summary>
    public Guid? CompanyId { get; private set; }

    /// <summary>Producto destino; nulo para eventos de plataforma.</summary>
    public Guid? ProductId { get; private set; }

    /// <summary>Versión del contrato del evento ("1", Doc 10 §2.2).</summary>
    public string SchemaVersion { get; private set; } = "1";

    /// <summary>Correlación de la operación origen (Doc 09 §6.3).</summary>
    public Guid? CorrelationId { get; private set; }

    /// <summary>Canal de entrega (Doc 10 §5.2): Normal o HighPriorityRevocation.</summary>
    public EventPriority Priority { get; private set; } = EventPriority.Normal;

    /// <summary>Payload JSON validado contra &lt;EventType&gt;.v1.json; sin PII (Doc 10 §2.2.1).</summary>
    public string PayloadJson { get; private set; } = "{}";

    /// <summary>Estado del mensaje (Doc 10 §4.2).</summary>
    public OutboxStatus Status { get; private set; } = OutboxStatus.Pending;

    /// <summary>Creación del mensaje (UTC).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Confirmación de entrega de todas las ramas del fan-out (UTC).</summary>
    public DateTimeOffset? DispatchedAt { get; private set; }

    /// <summary>
    /// Crea un mensaje Pending a partir del sobre común (Doc 10 §4.1). El payload
    /// se serializa una sola vez; occurredAt se fija en la transacción y no cambia.
    /// Recibe los campos primitivos del sobre para no acoplar el Domain a
    /// EventContracts (frontera Doc 01 §5.1).
    /// </summary>
    public static OutboxMessage Enqueue(
        Guid eventId,
        string eventType,
        DateTimeOffset occurredAtUtc,
        Guid? companyId,
        Guid? productId,
        string schemaVersion,
        Guid? correlationId,
        EventPriority priority,
        string payloadJson,
        DateTimeOffset nowUtc)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("El eventId del sobre es obligatorio (UUID v7).", nameof(eventId));
        }

        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new ArgumentException("El eventType del sobre es obligatorio.", nameof(eventType));
        }

        return new OutboxMessage(OutboxMessageId.From(eventId))
        {
            EventType = eventType,
            OccurredAt = occurredAtUtc,
            CompanyId = companyId,
            ProductId = productId,
            SchemaVersion = schemaVersion,
            CorrelationId = correlationId,
            Priority = priority,
            PayloadJson = payloadJson,
            Status = OutboxStatus.Pending,
            CreatedAt = nowUtc,
        };
    }

    /// <summary>Marca el mensaje como reclamado por un Worker (Doc 10 §4.2).</summary>
    public void MarkProcessing()
    {
        if (Status is not (OutboxStatus.Pending or OutboxStatus.Failed))
        {
            throw new InvalidOperationException(
                $"Solo un mensaje Pending/Failed puede pasar a Processing (estado actual: {Status}).");
        }

        Status = OutboxStatus.Processing;
    }

    /// <summary>
    /// Confirma la entrega: todas las ramas del fan-out ACKearon 2xx (Doc 10 §5.3).
    /// </summary>
    public void MarkDispatched(DateTimeOffset nowUtc)
    {
        if (Status is not (OutboxStatus.Processing or OutboxStatus.Pending))
        {
            throw new InvalidOperationException(
                $"Solo un mensaje Processing/Pending puede despacharse (estado actual: {Status}).");
        }

        Status = OutboxStatus.Dispatched;
        DispatchedAt = nowUtc;
    }

    /// <summary>
    /// Marca el mensaje como fallido (reintentos agotados; Doc 10 §5.5). El mensaje
    /// permanece visible para el panel de Dead Letter y el reprocesamiento manual.
    /// </summary>
    public void MarkFailed()
    {
        Status = OutboxStatus.Failed;
    }

    /// <summary>
    /// Re-encola el mensaje (reprocesamiento manual de Dead Letter, Doc 10 §5.5):
    /// conserva el eventId (idempotencia intacta) y occurredAt (inmutable, U5).
    /// </summary>
    public void Requeue()
    {
        Status = OutboxStatus.Pending;
    }
}
