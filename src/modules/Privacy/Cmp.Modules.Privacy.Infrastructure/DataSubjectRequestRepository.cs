using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>Repositorio EF de solicitudes de titulares (Doc 13 §2.3). RLS dual en la tabla.</summary>
public sealed class DataSubjectRequestRepository(PrivacyDbContext dbContext) : IDataSubjectRequestRepository
{
    public async Task<DataSubjectRequest?> GetByIdAsync(DataSubjectRequestId id, CancellationToken ct = default)
    {
        var row = await dbContext.Requests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null)
        {
            return null;
        }

        var transitions = await dbContext.RequestTransitions
            // Rastreadas: SyncAppendOnlyTransitions las reconoce como ya persistidas.
            .Where(t => t.RequestId == id.Value)
            .OrderBy(t => t.OccurredAtUtc)
            .ToListAsync(ct);

        // Se devuelve la instancia RASTREADA (no una copia rehidratada): las
        // transiciones posteriores deben persistirse vía ChangeTracker.
        row.LoadHistory(transitions.Select(t => t.ToDomain()));
        return row;
    }

    public async Task<IReadOnlyList<DataSubjectRequest>> ListByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await dbContext.Requests
            .AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.SubmittedAtUtc)
            .ToListAsync(ct);
        return await HydrateManyAsync(rows, ct);
    }

    public async Task<IReadOnlyList<DataSubjectRequest>> ListOpenAsync(CancellationToken ct = default)
    {
        var rows = await dbContext.Requests
            .AsNoTracking()
            .Where(r => r.Status != DataSubjectRequestStatus.Completed && r.Status != DataSubjectRequestStatus.Rejected)
            .OrderBy(r => r.DueAtUtc)
            .ToListAsync(ct);
        return await HydrateManyAsync(rows, ct);
    }

    public async Task<IReadOnlyList<DataSubjectRequest>> ListSlaAlertsAsync(
        DateTimeOffset nowUtc, CancellationToken ct = default) =>
        await dbContext.Requests
            .AsNoTracking()
            .Where(r => r.Status != DataSubjectRequestStatus.Completed && r.Status != DataSubjectRequestStatus.Rejected
                && r.DueAtUtc > nowUtc.AddDays(-30))
            .ToListAsync(ct);

    public async Task AddAsync(DataSubjectRequest request, CancellationToken ct = default)
    {
        // Las transiciones del historial se sincronizan en SaveChanges
        // (PrivacyDbContext.SyncAppendOnlyTransitions): aquí solo el agregado.
        await dbContext.Requests.AddAsync(request, ct);
    }

    private async Task<IReadOnlyList<DataSubjectRequest>> HydrateManyAsync(
        List<DataSubjectRequest> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var requestIds = rows.Select(r => r.Id.Value).ToList();
        var transitions = await dbContext.RequestTransitions
            .AsNoTracking()
            .Where(t => requestIds.Contains(t.RequestId))
            .OrderBy(t => t.OccurredAtUtc)
            .ToListAsync(ct);

        return rows.Select(row => ToDomain(row, transitions
                .Where(t => t.RequestId == row.Id.Value)
                .ToList()))
            .ToList();
    }

    private static DataSubjectRequest ToDomain(DataSubjectRequest row, List<RequestTransitionRow> transitions) =>
        DataSubjectRequest.Rehydrate(
            row.Id,
            row.UserId,
            row.CompanyId,
            row.RequestType,
            row.Status,
            row.AssignedToUserId,
            row.SubmittedAtUtc,
            row.DueAtUtc,
            row.ResolvedAtUtc,
            row.ResolutionNotes,
            transitions.Select(t => t.ToDomain()).ToList());
}
