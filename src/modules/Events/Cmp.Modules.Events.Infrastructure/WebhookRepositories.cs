using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>Repositorio de suscripciones webhook (Doc 10 §5.1).</summary>
public sealed class WebhookSubscriptionRepository(EventsDbContext dbContext) : IWebhookSubscriptionRepository
{
    public async Task AddAsync(WebhookSubscription subscription, CancellationToken ct = default) =>
        await dbContext.Subscriptions.AddAsync(subscription, ct);

    public Task<WebhookSubscription?> FindByIdAsync(WebhookSubscriptionId id, CancellationToken ct = default) =>
        dbContext.Subscriptions.FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<WebhookSubscription>> ListActiveAsync(CancellationToken ct = default) =>
        await dbContext.Subscriptions.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);

    public async Task<IReadOnlyList<WebhookSubscription>> ListAllAsync(CancellationToken ct = default) =>
        await dbContext.Subscriptions.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync(ct);

    public async Task SaveChangesAsync(CancellationToken ct = default) =>
        await dbContext.SaveChangesAsync(ct);
}

/// <summary>Repositorio de entregas webhook (Doc 10 §5.2.1).</summary>
public sealed class WebhookDeliveryRepository(EventsDbContext dbContext) : IWebhookDeliveryRepository
{
    public async Task AddAsync(WebhookDelivery delivery, CancellationToken ct = default) =>
        await dbContext.Deliveries.AddAsync(delivery, ct);

    public Task<WebhookDelivery?> FindByIdAsync(WebhookDeliveryId id, CancellationToken ct = default) =>
        dbContext.Deliveries.FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task<IReadOnlyList<WebhookDelivery>> ListDeadLetteredAsync(CancellationToken ct = default) =>
        await dbContext.Deliveries.AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.DeadLettered)
            .OrderBy(d => d.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<WebhookDelivery>> ListDeadLetteredByEventTypeAsync(
        string eventType, CancellationToken ct = default)
    {
        var eventIds = await dbContext.OutboxMessages.AsNoTracking()
            .Where(m => m.EventType == eventType)
            .Select(m => m.EventId)
            .ToListAsync(ct);

        if (eventIds.Count == 0)
        {
            return [];
        }

        return await dbContext.Deliveries
            .FromSqlRaw(
                "SELECT * FROM cmp_events.webhook_deliveries WHERE status = 3 AND event_id = ANY(@ids) ORDER BY created_at ASC",
                new NpgsqlParameter<Guid[]>("ids", eventIds.ToArray()))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<WebhookDelivery>> ListDueAsync(
        DateTimeOffset nowUtc, int limit, CancellationToken ct = default)
    {
        return await dbContext.Deliveries
            .Where(d => d.Status == DeliveryStatus.Pending && d.NextAttemptAt <= nowUtc)
            .OrderBy(d => d.Priority == Cmp.BuildingBlocks.Domain.EventPriority.HighPriorityRevocation ? 0 : 1)
            .ThenBy(d => d.NextAttemptAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<int> CountDeadLetteredAsync(CancellationToken ct = default)
    {
        // Contador para el dashboard (Doc 15 §5.2): solo lectura.
        return await dbContext.Deliveries.CountAsync(d => d.Status == DeliveryStatus.DeadLettered, ct);
    }

    public async Task SaveChangesAsync(CancellationToken ct = default) =>
        await dbContext.SaveChangesAsync(ct);
}
