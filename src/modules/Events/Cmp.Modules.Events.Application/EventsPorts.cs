using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Domain;

namespace Cmp.Modules.Events.Application;

/// <summary>Persistencia de mensajes del outbox (Doc 10 §4.1).</summary>
public interface IOutboxMessageRepository
{
    Task AddAsync(OutboxMessage message, CancellationToken ct = default);
    Task<OutboxMessage?> FindByEventIdAsync(Guid eventId, CancellationToken ct = default);
    Task<IReadOnlyList<OutboxMessage>> ListByRangeAsync(
        Guid? companyId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);
    Task<IReadOnlyList<OutboxMessage>> ListDueAsync(DateTimeOffset nowUtc, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<OutboxMessage>> FindDispatchedCandidatesAsync(CancellationToken ct = default);

    /// <summary>Contadores de distribución para el dashboard (Doc 15 §5.2): entregados
    /// en 24 h y pendientes. Solo lectura, contadores enteros.</summary>
    Task<(int DeliveredLast24h, int Pending)> CountDistributionAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Persistencia de suscripciones webhook (Doc 10 §5.1).</summary>
public interface IWebhookSubscriptionRepository
{
    Task AddAsync(WebhookSubscription subscription, CancellationToken ct = default);
    Task<WebhookSubscription?> FindByIdAsync(WebhookSubscriptionId id, CancellationToken ct = default);
    Task<IReadOnlyList<WebhookSubscription>> ListActiveAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WebhookSubscription>> ListAllAsync(CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>Persistencia de entregas webhook (Doc 10 §5.2.1).</summary>
public interface IWebhookDeliveryRepository
{
    Task AddAsync(WebhookDelivery delivery, CancellationToken ct = default);
    Task<WebhookDelivery?> FindByIdAsync(WebhookDeliveryId id, CancellationToken ct = default);
    Task<IReadOnlyList<WebhookDelivery>> ListDeadLetteredAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WebhookDelivery>> ListDeadLetteredByEventTypeAsync(string eventType, CancellationToken ct = default);
    Task<IReadOnlyList<WebhookDelivery>> ListDueAsync(DateTimeOffset nowUtc, int limit, CancellationToken ct = default);

    /// <summary>Contador de entregas en Dead Letter para el dashboard (Doc 15 §5.2).</summary>
    Task<int> CountDeadLetteredAsync(CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>
/// Resolución del secreto HMAC por KeyId desde el Secret Manager (Doc 10 §5.1).
/// La infraestructura lo implementa con ISecretVault; la aplicación solo conoce
/// el contrato.
/// </summary>
public interface ISigningSecretResolver
{
    Task<byte[]> ResolveAsync(string keyId, CancellationToken ct = default);

    /// <summary>Custodia el secreto en el Secret Manager (creación/rotación, Doc 10 §7.2).</summary>
    Task StoreAsync(string keyId, byte[] secret, CancellationToken ct = default);
}

/// <summary>
/// Cliente HTTP de entrega webhook (Doc 10 §5.2.1). La infraestructura lo implementa
/// con HttpClient (timeout 10 s / 5 s); las pruebas lo sustituyen.
/// </summary>
public interface IWebhookHttpSender
{
    /// <summary>
    /// Envía el webhook firmado. Devuelve el código HTTP, o null + errorCode en
    /// fallo de conexión/timeout. Nunca registra el payload (Doc 10 §5.1 regla 7).
    /// </summary>
    Task<WebhookHttpResult> SendAsync(WebhookSendRequest request, CancellationToken ct = default);
}

/// <summary>Solicitud de envío webhook firmado (Doc 10 §5.1).</summary>
public sealed record WebhookSendRequest(
    string TargetUrl,
    byte[] SigningSecret,
    Guid EventId,
    string EventType,
    string SchemaVersion,
    Guid? CorrelationId,
    string RawJsonBody,
    EventPriority Priority);

/// <summary>Resultado del envío HTTP (Doc 10 §5.3).</summary>
public sealed record WebhookHttpResult(int? HttpStatus, string? ErrorCode, bool TimedOut);
