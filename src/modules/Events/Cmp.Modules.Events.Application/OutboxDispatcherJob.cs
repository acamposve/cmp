using System.Text.Json;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Domain;

namespace Cmp.Modules.Events.Application;

/// <summary>
/// Fan-out del outbox hacia las suscripciones activas (Doc 10 §5.2.1): expande cada
/// mensaje en una entrega por suscripción suscrita al eventType. Cada rama es
/// independiente; el fallo de una no bloquea a las demás.
/// </summary>
public interface IOutboxFanOut
{
    /// <summary>
    /// Expande el mensaje en entregas (una por suscripción activa suscrita) y marca
    /// el mensaje Processing. Idempotente: la unicidad (event_id, subscription_id)
    /// evita duplicados en re-encolamientos.
    /// </summary>
    Task<int> FanOutAsync(OutboxMessage message, CancellationToken ct = default);
}

/// <summary>
/// Despachador del outbox (Doc 10 §4.2): reclama mensajes Pending con
/// FOR UPDATE SKIP LOCKED (prioridad alta primero), hace el fan-out y marca
/// Dispatched cuando todas las ramas confirman.
/// </summary>
public sealed class OutboxDispatcherJob(
    IOutboxMessageRepository outboxMessages,
    IWebhookSubscriptionRepository subscriptions,
    IWebhookDeliveryRepository deliveries,
    TimeProvider clock,
    IEventBus? eventBus = null)
{
    /// <summary>Ciclo de fan-out: mensajes Pending → entregas por suscripción.</summary>
    public async Task<int> RunAsync(int batchSize, CancellationToken ct = default)
    {
        var due = await outboxMessages.ListDueAsync(clock.GetUtcNow(), batchSize, ct);
        var processed = 0;

        foreach (var message in due)
        {
            ct.ThrowIfCancellationRequested();
            // El claim (ListDueAsync) ya marcó Processing atómicamente en BD
            // (UPDATE ... RETURNING con FOR UPDATE SKIP LOCKED, Doc 10 §4.2).

            // Consumo interno entre módulos: cada mensaje reclamado se publica una
            // sola vez hacia los handlers registrados (Doc 10 §4.3). Los handlers
            // son idempotentes y filtran por eventType.
            if (eventBus is not null)
            {
                using var payload = JsonDocument.Parse(message.PayloadJson);
                var envelope = new IntegrationEventEnvelope(
                    EventId: message.EventId,
                    EventType: message.EventType,
                    OccurredAtUtc: message.OccurredAt,
                    CompanyId: message.CompanyId,
                    ProductId: message.ProductId,
                    SchemaVersion: message.SchemaVersion,
                    CorrelationId: message.CorrelationId,
                    Priority: message.Priority,
                    Payload: payload);
                await eventBus.PublishToSubscribersAsync(envelope, ct);
            }

            var fanOut = 0;
            foreach (var subscription in await subscriptions.ListActiveAsync(ct))
            {
                if (!subscription.IsSubscribedTo(message.EventType))
                {
                    continue;
                }

                var delivery = WebhookDelivery.Create(
                    message.EventId, subscription.Id.Value, message.CompanyId,
                    message.Priority, clock.GetUtcNow());
                await deliveries.AddAsync(delivery, ct);
                fanOut++;
            }

            if (fanOut == 0)
            {
                // Sin suscriptores: el mensaje se considera entregado (no hay ramas).
                message.MarkDispatched(clock.GetUtcNow());
            }

            await outboxMessages.SaveChangesAsync(ct);
            await deliveries.SaveChangesAsync(ct);
            processed++;
        }

        return processed;
    }
}
