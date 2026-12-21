using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>Repositorio EF de bloqueos legales (Doc 13 §4.2). RLS dual en la tabla.</summary>
public sealed class LegalHoldRepository(PrivacyDbContext dbContext) : ILegalHoldRepository
{
    public async Task<LegalHold?> GetByIdAsync(LegalHoldId id, CancellationToken ct = default) =>
        await dbContext.LegalHolds.FirstOrDefaultAsync(h => h.Id == id, ct);

    public async Task<IReadOnlyList<LegalHold>> ListActiveByUserAsync(
        Guid userId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var rows = await dbContext.LegalHolds
            .AsNoTracking()
            .Where(h => h.UserId == userId
                && h.Status == LegalHoldStatus.Active
                && (h.ExpiresAtUtc == null || h.ExpiresAtUtc > nowUtc))
            .OrderByDescending(h => h.CreatedAtUtc)
            .ToListAsync(ct);
        return rows;
    }

    public async Task<IReadOnlyList<LegalHold>> ListByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await dbContext.LegalHolds
            .AsNoTracking()
            .Where(h => h.UserId == userId)
            .OrderByDescending(h => h.CreatedAtUtc)
            .ToListAsync(ct);
        return rows;
    }

    public async Task<IReadOnlyList<LegalHold>> ListAllAsync(CancellationToken ct = default)
    {
        var rows = await dbContext.LegalHolds
            .AsNoTracking()
            .OrderByDescending(h => h.CreatedAtUtc)
            .ToListAsync(ct);
        return rows;
    }

    public async Task AddAsync(LegalHold hold, CancellationToken ct = default) =>
        await dbContext.LegalHolds.AddAsync(hold, ct);

    public async Task UpdateAsync(LegalHold hold, CancellationToken ct = default)
    {
        dbContext.LegalHolds.Update(hold);
        await Task.CompletedTask;
    }
}

/// <summary>
/// Repositorio insert-only de evidencias de Crypto-Shredding (Doc 13 §4.1 paso 5):
/// jamás se actualizan ni eliminan filas (constitution §16.2); la tabla además
/// cuenta con trigger anti-mutación en la migración.
/// </summary>
public sealed class ShreddingExecutionRepository(PrivacyDbContext dbContext) : IShreddingExecutionRepository
{
    public async Task AddAsync(ShreddingExecution execution, CancellationToken ct = default) =>
        await dbContext.ShreddingExecutions.AddAsync(execution, ct);

    public async Task<IReadOnlyList<ShreddingExecution>> ListByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await dbContext.ShreddingExecutions
            .AsNoTracking()
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.ExecutedAtUtc)
            .ToListAsync(ct);
        return rows;
    }

    public async Task<IReadOnlyList<ShreddingExecution>> ListRecentAsync(int limit, CancellationToken ct = default)
    {
        var rows = await dbContext.ShreddingExecutions
            .AsNoTracking()
            .OrderByDescending(e => e.ExecutedAtUtc)
            .Take(limit)
            .ToListAsync(ct);
        return rows;
    }
}
