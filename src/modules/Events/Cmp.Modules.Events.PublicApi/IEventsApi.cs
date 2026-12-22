namespace Cmp.Modules.Events.PublicApi;

/// <summary>
/// Contrato público del módulo Events (Doc 10 §7.1): gestión de suscripciones
/// webhook, consulta y reprocesamiento de Dead Letter, y Sync Digest para la
/// reconciliación pull de productos (Doc 10 §6.4, Doc 09 §5).
/// </summary>
public interface IEventsApi
{
    // ==== Suscripciones webhook (Doc 10 §7.2) ====

    /// <summary>Lista las suscripciones webhook (CMP Admin).</summary>
    Task<IReadOnlyList<WebhookSubscriptionDto>> ListSubscriptionsAsync(CancellationToken ct = default);

    /// <summary>
    /// Registra una suscripción webhook. Devuelve el secreto HMAC en claro UNA sola
    /// vez (Doc 10 §7.2: única visualización, mismo patrón que credenciales M2M).
    /// </summary>
    Task<WebhookSecretRevealDto> CreateSubscriptionAsync(
        CreateWebhookSubscriptionRequest request, CancellationToken ct = default);

    /// <summary>
    /// Rota el secreto HMAC sin downtime (Doc 10 §5.1 regla 4). Devuelve el nuevo
    /// secreto UNA sola vez; el anterior permanece verificable hasta la ventana.
    /// </summary>
    Task<WebhookSecretRevealDto> RotateSecretAsync(
        Guid subscriptionId, CancellationToken ct = default);

    /// <summary>Desactiva la suscripción (deja de recibir entregas).</summary>
    Task DeactivateSubscriptionAsync(Guid subscriptionId, CancellationToken ct = default);

    // ==== Dead Letter (Doc 10 §5.5) ====

    /// <summary>Dead Letter abierta (no reprocesada), paginada (Doc 10 §7.2).</summary>
    Task<IReadOnlyList<DeadLetterDeliveryDto>> GetDeadLettersAsync(CancellationToken ct = default);

    /// <summary>
    /// Reprocesa una entrega de Dead Letter: re-encola con intento nuevo conservando
    /// el eventId (idempotencia intacta, Doc 10 §5.5 regla 2).
    /// </summary>
    Task<bool> ReprocessDeadLetterAsync(Guid deliveryId, CancellationToken ct = default);

    /// <summary>
    /// Reprocesamiento masivo por eventType (Doc 10 §7.2 reprocess-batch).
    /// Devuelve la cantidad de entregas re-encoladas.
    /// </summary>
    Task<int> ReprocessDeadLetterBatchAsync(string? eventType, CancellationToken ct = default);

    // ==== Sync Digest (Doc 10 §6.4, Doc 09 §5) ====

    /// <summary>
    /// Devuelve los eventos recientes por empresa y rango temporal, sin PII, para
    /// que los productos detecten eventos perdidos tras una caída (pull).
    /// </summary>
    Task<SyncDigestDto> GetSyncDigestAsync(
        Guid? companyId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary>Distribución de eventos para el dashboard (Doc 15 §5.2): entregados
    /// en 24 h, pendientes y Dead Letter. Solo lectura, contadores enteros.</summary>
    Task<EventDistributionSummaryDto> GetEventDistributionAsync(CancellationToken ct = default);
}

/// <summary>Distribución de eventos para el dashboard (Doc 15 §6.1, Doc 10).</summary>
public sealed record EventDistributionSummaryDto(
    int DeliveredLast24h, int Pending, int DeadLetter, double AverageDeliverySeconds);

/// <summary>Suscripción webhook (sin secretos, Doc 10 §7.2).</summary>
public sealed record WebhookSubscriptionDto(
    Guid SubscriptionId,
    Guid ProductId,
    string TargetUrl,
    IReadOnlyList<string> EventTypesFilter,
    string SigningSecretKeyId,
    string? RotatedSecretKeyId,
    DateTimeOffset? RotatedSecretExpiresAt,
    bool IsActive,
    DateTimeOffset CreatedAt);

/// <summary>Solicitud de creación de suscripción webhook.</summary>
public sealed record CreateWebhookSubscriptionRequest(
    Guid ProductId,
    string TargetUrl,
    IReadOnlyList<string> EventTypesFilter);

/// <summary>
/// Secreto HMAC revelado UNA sola vez en creación/rotación (Doc 10 §7.2).
/// </summary>
public sealed record WebhookSecretRevealDto(
    Guid SubscriptionId,
    string SigningSecretKeyId,
    string SigningSecretPlaintext,
    DateTimeOffset CreatedAtUtc);

/// <summary>Entrega en Dead Letter (Doc 10 §5.5).</summary>
public sealed record DeadLetterDeliveryDto(
    Guid DeliveryId,
    Guid EventId,
    string EventType,
    Guid SubscriptionId,
    int AttemptCount,
    int MaxAttempts,
    int? LastHttpStatus,
    string? LastErrorCode,
    DateTimeOffset CreatedAt);

/// <summary>
/// Sync Digest para reconciliación pull (Doc 10 §6.4): eventos recientes sin PII.
/// </summary>
public sealed record SyncDigestDto(
    Guid? CompanyId,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    IReadOnlyList<SyncDigestEventDto> Events);

/// <summary>Evento resumido del Sync Digest (solo IDs técnicos y estados, Doc 10 §2.2.1).</summary>
public sealed record SyncDigestEventDto(
    Guid EventId,
    string EventType,
    DateTimeOffset OccurredAt,
    Guid? CompanyId,
    Guid? ProductId,
    string SchemaVersion,
    string Status);
