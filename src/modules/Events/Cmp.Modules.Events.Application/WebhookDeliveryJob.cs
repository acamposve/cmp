using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Domain;

namespace Cmp.Modules.Events.Application;

/// <summary>
/// Entregador webhook (Doc 10 §5.2.1-§5.4): toma entregas Pending vencidas, envía
/// el webhook firmado HMAC-SHA256 y clasifica la respuesta (2xx → Delivered;
/// 408/429/5xx/timeout → backoff; 400/401/403/404/410 → Dead Letter directa).
/// Nunca registra secretos ni payloads (Doc 10 §5.1 regla 7).
/// </summary>
public sealed class WebhookDeliveryJob(
    IWebhookDeliveryRepository deliveryRepository,
    IOutboxMessageRepository outboxMessages,
    IWebhookSubscriptionRepository subscriptions,
    ISigningSecretResolver secretResolver,
    IWebhookHttpSender httpSender,
    TimeProvider clock)
{
    /// <summary>Ciclo de entrega: procesa hasta <paramref name="batchSize"/> entregas vencidas.</summary>
    public async Task<int> RunAsync(int batchSize, CancellationToken ct = default)
    {
        var due = await deliveryRepository.ListDueAsync(clock.GetUtcNow(), batchSize, ct);
        var outboxByEvent = await LoadOutboxIndexAsync(due.Select(d => d.EventId), ct);
        var subscriptionCache = new Dictionary<Guid, WebhookSubscription>();
        var processed = 0;

        foreach (var delivery in due)
        {
            ct.ThrowIfCancellationRequested();
            await DeliverAsync(delivery, outboxByEvent, subscriptionCache, ct);
            processed++;
        }

        await deliveryRepository.SaveChangesAsync(ct);
        await CompleteOutboxWhenAllBranchesSettledAsync(ct);
        return processed;
    }

    private async Task DeliverAsync(
        WebhookDelivery delivery,
        IReadOnlyDictionary<Guid, OutboxMessage> outboxByEvent,
        Dictionary<Guid, WebhookSubscription> subscriptionCache,
        CancellationToken ct)
    {
        if (!outboxByEvent.TryGetValue(delivery.EventId, out var message))
        {
            // El evento ya no existe (purga): la entrega no puede proceder.
            delivery.MarkPermanentFailure(null, "OutboxMessageMissing");
            return;
        }

        var subscription = await GetSubscriptionAsync(subscriptionCache, delivery.SubscriptionId, ct);
        if (subscription is null || !subscription.IsActive)
        {
            delivery.MarkPermanentFailure(null, "SubscriptionInactive");
            return;
        }

        var secret = await secretResolver.ResolveAsync(subscription.SigningSecretKeyId, ct);
        var request = new WebhookSendRequest(
            subscription.TargetUrl,
            secret,
            message.EventId,
            message.EventType,
            message.SchemaVersion,
            message.CorrelationId,
            message.PayloadJson,
            delivery.Priority);

        delivery.MarkInFlight();
        var result = await httpSender.SendAsync(request, ct);
        var errorClass = RetryBackoffPolicy.Classify(result.HttpStatus, result.TimedOut);

        switch (errorClass)
        {
            case DeliveryErrorClass.Success:
                delivery.MarkDelivered(clock.GetUtcNow());
                break;
            case DeliveryErrorClass.Permanent:
                delivery.MarkPermanentFailure(result.HttpStatus, result.ErrorCode);
                break;
            default:
                delivery.MarkTransientFailure(
                    result.HttpStatus, result.ErrorCode, clock.GetUtcNow(), jitterFactor: 1.0);
                break;
        }
    }

    /// <summary>
    /// Marca Dispatched el mensaje del outbox cuando TODAS sus ramas confirmaron
    /// (Doc 10 §5.2.1: outbox 'Delivered' cuando todas las ramas confirman).
    /// </summary>
    private async Task CompleteOutboxWhenAllBranchesSettledAsync(CancellationToken ct)
    {
        var settled = await outboxMessages.FindDispatchedCandidatesAsync(ct);
        foreach (var message in settled)
        {
            message.MarkDispatched(clock.GetUtcNow());
        }

        await outboxMessages.SaveChangesAsync(ct);
    }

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

    private async Task<WebhookSubscription?> GetSubscriptionAsync(
        Dictionary<Guid, WebhookSubscription> cache, Guid subscriptionId, CancellationToken ct)
    {
        if (cache.TryGetValue(subscriptionId, out var cached))
        {
            return cached;
        }

        var subscription = await subscriptions.FindByIdAsync(
            WebhookSubscriptionId.From(subscriptionId), ct);
        if (subscription is not null)
        {
            cache[subscriptionId] = subscription;
        }

        return subscription;
    }
}
