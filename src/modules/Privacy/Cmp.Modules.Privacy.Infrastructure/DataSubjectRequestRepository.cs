using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>Repositorio EF de solicitudes de titulares (Doc 13 §2.3). RLS dual en la tabla.</summary>
public sealed class DataSubjectRequestRepository(PrivacyDbContext dbContext) : IDataSubjectRequestRepository
{
    public async Task<DataSubjectRequest?> GetByIdAsync(DataSubjectRequestId id, CancellationToken ct = default) =>
        await dbContext.Requests
            .Include(r => r.History)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<DataSubjectRequest>> ListByUserAsync(Guid userId, CancellationToken ct = default) =>
        await dbContext.Requests
            .Include(r => r.History)
            .AsNoTracking()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.SubmittedAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<DataSubjectRequest>> ListOpenAsync(CancellationToken ct = default) =>
        await dbContext.Requests
            .Include(r => r.History)
            .AsNoTracking()
            .Where(r => r.Status != DataSubjectRequestStatus.Completed && r.Status != DataSubjectRequestStatus.Rejected)
            .OrderBy(r => r.DueAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<DataSubjectRequest>> ListSlaAlertsAsync(
        DateTimeOffset nowUtc, CancellationToken ct = default) =>
        await dbContext.Requests
            .AsNoTracking()
            .Where(r => r.Status != DataSubjectRequestStatus.Completed && r.Status != DataSubjectRequestStatus.Rejected
                && r.DueAtUtc > nowUtc.AddDays(-30))
            .ToListAsync(ct);

    public async Task AddAsync(DataSubjectRequest request, CancellationToken ct = default)
    {
        await dbContext.Requests.AddAsync(request, ct);
        foreach (var transition in request.History)
        {
            await dbContext.RequestTransitions.AddAsync(RequestTransitionRow.FromDomain(transition), ct);
        }
    }
}
