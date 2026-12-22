using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Events.Domain;
using Cmp.Modules.Events.PublicApi;

namespace Cmp.Modules.Events.Application;

/// <summary>
/// Implementación del contrato público IEventsApi (Doc 10 §7.1). Delega en los
/// repositorios del módulo; la encolación viaja por IOutboxWriter (puerto
/// transversal, Doc 01 §4.4).
/// </summary>
public sealed class EventsApi(
    IOutboxMessageRepository outboxMessages,
    IWebhookSubscriptionRepository subscriptionRepository,
    IWebhookDeliveryRepository deliveryRepository,
    ISigningSecretResolver secretResolver,
    TimeProvider clock) : PublicApi.IEventsApi
{
    public async Task<IReadOnlyList<PublicApi.WebhookSubscriptionDto>> ListSubscriptionsAsync(CancellationToken ct = default)
    {
        var all = await subscriptionRepository.ListAllAsync(ct);
        return all.Select(Map).ToList();
    }

    public async Task<PublicApi.WebhookSecretRevealDto> CreateSubscriptionAsync(
        PublicApi.CreateWebhookSubscriptionRequest request, CancellationToken ct = default)
    {
        // Secreto HMAC aleatorio de 256 bits, independiente por producto y endpoint
        // (Doc 10 §5.1 regla 5). Se devuelve en claro UNA sola vez (Doc 10 §7.2).
        var secretBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var secretPlaintext = Convert.ToHexString(secretBytes).ToLowerInvariant();
        var keyId = $"whsec-{Guid.CreateVersion7():n}";

        var subscription = WebhookSubscription.Create(
            request.ProductId, request.TargetUrl, request.EventTypesFilter, keyId, clock.GetUtcNow());
        await subscriptionRepository.AddAsync(subscription, ct);
        await subscriptionRepository.SaveChangesAsync(ct);
        await secretResolver.StoreAsync(keyId, secretBytes, ct);

        return new PublicApi.WebhookSecretRevealDto(
            subscription.Id.Value, keyId, secretPlaintext, clock.GetUtcNow());
    }

    public async Task<PublicApi.WebhookSecretRevealDto> RotateSecretAsync(
        Guid subscriptionId, CancellationToken ct = default)
    {
        var subscription = await subscriptionRepository.FindByIdAsync(WebhookSubscriptionId.From(subscriptionId), ct)
            ?? throw new InvalidOperationException($"Suscripción {subscriptionId} no encontrada.");

        var secretBytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var secretPlaintext = Convert.ToHexString(secretBytes).ToLowerInvariant();
        var keyId = $"whsec-{Guid.CreateVersion7():n}";

        // Ventana de gracia de 24 h para la clave anterior (Doc 10 §5.1 regla 4).
        subscription.RotateSecret(keyId, clock.GetUtcNow().AddHours(24));
        await subscriptionRepository.SaveChangesAsync(ct);
        await secretResolver.StoreAsync(keyId, secretBytes, ct);

        return new PublicApi.WebhookSecretRevealDto(
            subscription.Id.Value, keyId, secretPlaintext, clock.GetUtcNow());
    }

    public async Task DeactivateSubscriptionAsync(Guid subscriptionId, CancellationToken ct = default)
    {
        var subscription = await subscriptionRepository.FindByIdAsync(WebhookSubscriptionId.From(subscriptionId), ct)
            ?? throw new InvalidOperationException($"Suscripción {subscriptionId} no encontrada.");
        subscription.Deactivate();
        await subscriptionRepository.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PublicApi.DeadLetterDeliveryDto>> GetDeadLettersAsync(CancellationToken ct = default)
    {
        var deadLettered = await deliveryRepository.ListDeadLetteredAsync(ct);
        var outboxByEvent = await LoadOutboxIndexAsync(deadLettered.Select(d => d.EventId), ct);
        return deadLettered.Select(d => MapDeadLetter(d, outboxByEvent)).ToList();
    }

    public async Task<bool> ReprocessDeadLetterAsync(Guid deliveryId, CancellationToken ct = default)
    {
        var delivery = await deliveryRepository.FindByIdAsync(WebhookDeliveryId.From(deliveryId), ct);
        if (delivery is null || delivery.Status != DeliveryStatus.DeadLettered)
        {
            return false;
        }

        delivery.Requeue(clock.GetUtcNow());
        await deliveryRepository.SaveChangesAsync(ct);
        return true;
    }

    public async Task<int> ReprocessDeadLetterBatchAsync(string? eventType, CancellationToken ct = default)
    {
        var deadLettered = eventType is null
            ? await deliveryRepository.ListDeadLetteredAsync(ct)
            : await deliveryRepository.ListDeadLetteredByEventTypeAsync(eventType, ct);

        var now = clock.GetUtcNow();
        foreach (var delivery in deadLettered)
        {
            delivery.Requeue(now);
        }

        await deliveryRepository.SaveChangesAsync(ct);
        return deadLettered.Count;
    }

    public async Task<PublicApi.SyncDigestDto> GetSyncDigestAsync(
        Guid? companyId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var messages = await outboxMessages.ListByRangeAsync(companyId, fromUtc, toUtc, ct);
        return new PublicApi.SyncDigestDto(
            companyId,
            fromUtc,
            toUtc,
            messages.Select(m => new PublicApi.SyncDigestEventDto(
                m.EventId, m.EventType, m.OccurredAt, m.CompanyId, m.ProductId,
                m.SchemaVersion, m.Status.ToString())).ToList());
    }

    public async Task<PublicApi.EventDistributionSummaryDto> GetEventDistributionAsync(
        CancellationToken ct = default)
    {
        // Distribución para el dashboard (Doc 15 §5.2): contadores enteros, solo lectura.
        var now = clock.GetUtcNow();
        var (deliveredLast24h, pending) = await outboxMessages.CountDistributionAsync(now, ct);
        var deadLetter = await deliveryRepository.CountDeadLetteredAsync(ct);
        return new PublicApi.EventDistributionSummaryDto(deliveredLast24h, pending, deadLetter, 0);
    }

    // ==== helpers ====

    private async Task<IReadOnlyDictionary<Guid, OutboxMessage>> LoadOutboxIndexAsync(
        IEnumerable<Guid> eventIds, CancellationToken ct)
    {
        var index = new Dictionary<Guid, OutboxMessage>();
        foreach (var eventId in eventIds.Distinct())
        {
            var message = await outboxMessages.FindByEventIdAsync(eventId, ct);
            if (message is not null)
            {
                index[eventId] = message;
            }
        }

        return index;
    }

    private static PublicApi.WebhookSubscriptionDto Map(WebhookSubscription subscription) => new(
        subscription.Id.Value, subscription.ProductId, subscription.TargetUrl,
        subscription.EventTypesFilter, subscription.SigningSecretKeyId,
        subscription.RotatedSecretKeyId, subscription.RotatedSecretExpiresAt,
        subscription.IsActive, subscription.CreatedAt);

    private static PublicApi.DeadLetterDeliveryDto MapDeadLetter(
        WebhookDelivery delivery, IReadOnlyDictionary<Guid, OutboxMessage> outboxByEvent) =>
        new(
            delivery.Id.Value,
            delivery.EventId,
            outboxByEvent.TryGetValue(delivery.EventId, out var message) ? message.EventType : "?",
            delivery.SubscriptionId,
            delivery.AttemptCount,
            delivery.MaxAttempts,
            delivery.LastHttpStatus,
            delivery.LastErrorCode,
            delivery.CreatedAt);
}
