using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Política de reintentos con backoff exponencial y jitter (Doc 10 §5.4).
/// Canal Normal: 10 s → 30 s → 2 m → 10 m → 30 m → 2 h (jitter uniforme ±20 %).
/// HighPriorityRevocation: primer reintento a 2 s y luego la misma escala; el
/// objetivo es latencia mínima de la primera entrega (Doc 10 §5.2).
/// </summary>
public static class RetryBackoffPolicy
{
    /// <summary>Retardos base del canal estándar (Doc 10 §5.4).</summary>
    private static readonly TimeSpan[] NormalDelays =
    [
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(6),
        TimeSpan.FromHours(12),
    ];

    /// <summary>Retardos rápidos iniciales del canal Push Revocation (Doc 10 §5.2).</summary>
    private static readonly TimeSpan[] HighPriorityDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(3),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(6),
        TimeSpan.FromHours(12),
    ];

    /// <summary>
    /// Calcula el retardo del siguiente reintento. <paramref name="attemptCount"/> es
    /// el número de intentos YA realizados (1 = primer reintento). El jitter es un
    /// factor uniforme en [1 - jitter, 1 + jitter] (±20 % por defecto, Doc 10 §5.4).
    /// </summary>
    public static TimeSpan NextDelay(
        EventPriority priority,
        int attemptCount,
        double jitterFactor = 1.0,
        double jitter = 0.20)
    {
        var schedule = priority == EventPriority.HighPriorityRevocation
            ? HighPriorityDelays
            : NormalDelays;

        var index = Math.Clamp(attemptCount - 1, 0, schedule.Length - 1);
        var baseDelay = schedule[index];

        // El jitter se aplica acotado: el factor debe quedar dentro de [1-j, 1+j].
        var clamped = Math.Clamp(jitterFactor, 1.0 - jitter, 1.0 + jitter);
        return TimeSpan.FromMilliseconds(baseDelay.TotalMilliseconds * clamped);
    }

    /// <summary>
    /// Clasifica la respuesta HTTP (Doc 10 §5.3): transitoria (reintento), permanente
    /// (Dead Letter directa) o éxito (ACK).
    /// </summary>
    public static DeliveryErrorClass Classify(int? httpStatus, bool timedOut)
    {
        if (timedOut)
        {
            return DeliveryErrorClass.Transient;
        }

        return httpStatus switch
        {
            null => DeliveryErrorClass.Transient, // error de conexión/DNS/TLS
            >= 200 and < 300 => DeliveryErrorClass.Success,
            408 or 429 => DeliveryErrorClass.Transient,
            >= 500 and <= 599 => DeliveryErrorClass.Transient,
            400 or 401 or 403 or 404 or 410 => DeliveryErrorClass.Permanent,
            _ => DeliveryErrorClass.Transient, // 3xx y 4xx restantes: conservador
        };
    }
}

/// <summary>Clase de error de entrega (Doc 10 §5.3).</summary>
public enum DeliveryErrorClass
{
    /// <summary>ACK 2xx dentro de la ventana.</summary>
    Success,

    /// <summary>408/429/5xx/timeout/conexión: reintento con backoff.</summary>
    Transient,

    /// <summary>400/401/403/404/410: Dead Letter directa (constitution §19.4).</summary>
    Permanent,
}
