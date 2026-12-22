using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>
/// Repositorio del outbox sobre EventsDbContext (Doc 10 §4.1). El claim del
/// Worker usa FOR UPDATE SKIP LOCKED vía SQL crudo (Doc 10 §4.2).
/// </summary>
public sealed class OutboxMessageRepository(EventsDbContext dbContext) : IOutboxMessageRepository
{
    public async Task AddAsync(OutboxMessage message, CancellationToken ct = default) =>
        await dbContext.OutboxMessages.AddAsync(message, ct);

    public async Task<OutboxMessage?> FindByEventIdAsync(Guid eventId, CancellationToken ct = default) =>
        await dbContext.OutboxMessages.FirstOrDefaultAsync(m => m.Id == new OutboxMessageId(eventId), ct);

    public async Task<IReadOnlyList<OutboxMessage>> ListByRangeAsync(
        Guid? companyId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var query = dbContext.OutboxMessages.AsNoTracking()
            .Where(m => m.OccurredAt >= fromUtc && m.OccurredAt < toUtc);
        if (companyId.HasValue)
        {
            query = query.Where(m => m.CompanyId == companyId);
        }

        var items = await query.OrderBy(m => m.OccurredAt).Take(500).ToListAsync(ct);
        return items;
    }

    public async Task<IReadOnlyList<OutboxMessage>> ListDueAsync(
        DateTimeOffset nowUtc, int limit, CancellationToken ct = default)
    {
        // Claim atómico (Doc 10 §4.2): UPDATE ... RETURNING sobre los ids
        // seleccionados con FOR UPDATE SKIP LOCKED. Un solo statement = atómico
        // sin depender de una transacción externa; los workers concurrentes
        // obtienen lotes disjuntos.
        var claimed = await dbContext.Database.SqlQuery<ClaimedRow>($"""
            WITH due AS (
                SELECT event_id
                FROM cmp_events.outbox_messages
                WHERE status = 0
                ORDER BY priority DESC, occurred_at ASC
                LIMIT {limit}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE cmp_events.outbox_messages o
            SET status = 1
            FROM due
            WHERE o.event_id = due.event_id
            RETURNING o.event_id AS "EventId", o.priority AS "Priority", o.occurred_at AS "OccurredAt"
            """).ToListAsync(ct);

        if (claimed.Count == 0)
        {
            return [];
        }

        // Materialización por SQL con parámetro array: el Contains sobre
        // propiedades con conversión de Id no traduce a SQL de forma fiable.
        var messages = await dbContext.OutboxMessages
            .FromSqlRaw(
                "SELECT * FROM cmp_events.outbox_messages WHERE event_id = ANY(@ids)",
                new NpgsqlParameter<Guid[]>("ids", claimed.Select(c => c.EventId).ToArray()))
            .ToListAsync(ct);
        return messages
            .OrderBy(m => m.Priority == EventPriority.HighPriorityRevocation ? 0 : 1)
            .ThenBy(m => m.OccurredAt)
            .ToList();
    }

    private sealed record ClaimedRow(Guid EventId, short Priority, DateTimeOffset OccurredAt);

    public async Task<IReadOnlyList<OutboxMessage>> FindDispatchedCandidatesAsync(CancellationToken ct = default)
    {
        // Mensajes Processing cuyas entregas están todas resueltas
        // (Delivered o DeadLettered): candidatos a Dispatched o Failed.
        var candidates = await dbContext.Database.SqlQuery<DispatchedCandidateRow>($"""
            SELECT o.event_id AS "EventId",
                   o.status AS "Status",
                   COUNT(d.delivery_id) AS "TotalBranches",
                   COUNT(d.delivery_id) FILTER (WHERE d.status IN (0, 1)) AS "OpenBranches"
            FROM cmp_events.outbox_messages o
            LEFT JOIN cmp_events.webhook_deliveries d ON d.event_id = o.event_id
            WHERE o.status = 1
            GROUP BY o.event_id, o.status
            HAVING COUNT(d.delivery_id) FILTER (WHERE d.status IN (0, 1)) = 0
            """).ToListAsync(ct);

        if (candidates.Count == 0)
        {
            return [];
        }

        var eventIds = candidates.Select(c => c.EventId).ToList();
        return await dbContext.OutboxMessages
            .FromSqlRaw(
                "SELECT * FROM cmp_events.outbox_messages WHERE event_id = ANY(@ids)",
                new NpgsqlParameter<Guid[]>("ids", eventIds.ToArray()))
            .ToListAsync(ct);
    }

    public async Task<(int DeliveredLast24h, int Pending)> CountDistributionAsync(
        DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        // Contadores para el dashboard (Doc 15 §5.2): solo lectura, contadores enteros.
        var deliveredLast24h = await dbContext.OutboxMessages
            .CountAsync(m => m.Status == OutboxStatus.Dispatched && m.OccurredAt >= nowUtc.AddHours(-24), ct);
        var pending = await dbContext.OutboxMessages
            .CountAsync(m => m.Status == OutboxStatus.Pending, ct);
        return (deliveredLast24h, pending);
    }

    public async Task SaveChangesAsync(CancellationToken ct = default) =>
        await dbContext.SaveChangesAsync(ct);

    private sealed record DispatchedCandidateRow(Guid EventId, short Status, long TotalBranches, long OpenBranches);
}
