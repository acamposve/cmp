using Cmp.Modules.SecurityIncidents.Application;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.SecurityIncidents.Infrastructure;

/// <summary>
/// Almacén append-only de señales de detección (Doc 14 §3.3): INSERT puro; la
/// purga 90d la ejecuta el trabajo de retención. La tabla vive en cmp_security
/// con trigger anti-mutación (migración 0001).
/// </summary>
public sealed class DetectionSignalRepository(SecurityIncidentsDbContext db) : IDetectionSignalRepository
{
    public async Task AddAsync(DetectionSignal signal, CancellationToken ct = default)
    {
        db.DetectionSignals.Add(new DetectionSignalRow
        {
            Id = Guid.CreateVersion7(),
            SignalType = signal.SignalType,
            ActorKey = signal.ActorKey,
            CompanyId = signal.CompanyId,
            UserId = signal.UserId,
            OccurredAt = signal.OccurredAt,
            CorrelationId = signal.CorrelationId,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> CountRecentAsync(string signalType, string actorKey, TimeSpan window, DateTimeOffset nowUtc, CancellationToken ct = default) =>
        await db.DetectionSignals.AsNoTracking()
            .Where(s => s.SignalType == signalType && s.ActorKey == actorKey && s.OccurredAt >= nowUtc - window)
            .CountAsync(ct);

    public async Task<IReadOnlyList<DetectionSignalOffender>> ListOffendersAsync(
        string signalType, int threshold, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var rows = await db.DetectionSignals.AsNoTracking()
            .Where(s => s.SignalType == signalType && s.OccurredAt >= fromUtc && s.OccurredAt <= toUtc)
            .Select(s => new { s.ActorKey, s.CompanyId, s.UserId })
            .ToListAsync(ct);

        return [.. rows
            .GroupBy(s => s.ActorKey)
            .Where(g => g.Count() >= threshold)
            .Select(g => new DetectionSignalOffender(g.Key, g.First().CompanyId, g.First().UserId))];
    }

    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        var cutoff = cutoffUtc.UtcDateTime;
        return await db.DetectionSignals.Where(s => s.OccurredAt < cutoffUtc).ExecuteDeleteAsync(ct);
    }
}
