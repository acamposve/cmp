namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Estado del mensaje del Transactional Outbox (Doc 10 §4.1-§4.2).
/// </summary>
public enum OutboxStatus
{
    /// <summary>En cola, visible para el claim del Worker (Doc 10 §4.2).</summary>
    Pending = 0,

    /// <summary>Reclamado por un Worker (FOR UPDATE SKIP LOCKED), en entrega.</summary>
    Processing = 1,

    /// <summary>Todas las ramas del fan-out confirmaron 2xx (Doc 10 §5.3).</summary>
    Dispatched = 2,

    /// <summary>Agotó la política de reintentos; visible en Dead Letter (Doc 10 §5.5).</summary>
    Failed = 3,
}

/// <summary>
/// Estado de una entrega webhook individual (Doc 10 §5.3-§5.5).
/// </summary>
public enum DeliveryStatus
{
    /// <summary>Esperando intento (next_attempt_at).</summary>
    Pending = 0,

    /// <summary>Reclamada por un Worker, HTTP en vuelo.</summary
    InFlight = 1,

    /// <summary>ACK 2xx dentro de la ventana (Doc 10 §5.3).</summary>
    Delivered = 2,

    /// <summary>Errores permanentes o reintentos agotados (Doc 10 §5.5).</summary>
    DeadLettered = 3,
}
