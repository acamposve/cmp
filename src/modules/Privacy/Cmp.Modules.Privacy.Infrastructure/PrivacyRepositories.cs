using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>Repositorio EF de consentimientos (Doc 13 §2.1). RLS dual en la tabla.</summary>
public sealed class ConsentRepository(PrivacyDbContext dbContext) : IConsentRepository
{
    public async Task<ConsentRecord?> GetByIdAsync(ConsentId id, CancellationToken ct = default)
    {
        var row = await dbContext.Consents.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (row is null)
        {
            return null;
        }

        var transitions = await dbContext.ConsentTransitions
            // Rastreadas: SyncAppendOnlyTransitions las reconoce como ya persistidas.
            .Where(t => t.ConsentId == id.Value)
            .OrderBy(t => t.OccurredAtUtc)
            .ToListAsync(ct);

        // Se devuelve la instancia RASTREADA (no una copia rehidratada): la revocación
        // posterior debe persistirse vía ChangeTracker + SyncAppendOnlyTransitions.
        row.LoadHistory(transitions.Select(t => t.ToDomain()));
        return row;
    }

    public async Task<ConsentRecord?> GetActiveByUserAndPurposeAsync(
        Guid userId, string purpose, CancellationToken ct = default)
    {
        var row = await dbContext.Consents
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Purpose == purpose && c.Status == ConsentStatus.Active, ct);
        if (row is null)
        {
            return null;
        }

        var transitions = await dbContext.ConsentTransitions
            // Rastreadas: SyncAppendOnlyTransitions las reconoce como ya persistidas.
            .Where(t => t.ConsentId == row.Id.Value)
            .OrderBy(t => t.OccurredAtUtc)
            .ToListAsync(ct);
        row.LoadHistory(transitions.Select(t => t.ToDomain()));
        return row;
    }

    public async Task<IReadOnlyList<ConsentRecord>> ListByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await dbContext.Consents
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.GrantedAtUtc)
            .ToListAsync(ct);
        return await HydrateManyAsync(rows, ct);
    }

    public async Task AddAsync(ConsentRecord consent, CancellationToken ct = default)
    {
        // Las transiciones del historial se sincronizan en SaveChanges
        // (PrivacyDbContext.SyncAppendOnlyTransitions): aquí solo el agregado.
        await dbContext.Consents.AddAsync(consent, ct);
    }

    private async Task<IReadOnlyList<ConsentRecord>> HydrateManyAsync(
        List<ConsentRecord> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var consentIds = rows.Select(r => r.Id.Value).ToList();
        var transitions = await dbContext.ConsentTransitions
            .AsNoTracking()
            .Where(t => consentIds.Contains(t.ConsentId))
            .OrderBy(t => t.OccurredAtUtc)
            .ToListAsync(ct);

        return rows.Select(row => ToDomain(row, transitions
                .Where(t => t.ConsentId == row.Id.Value)
                .ToList()))
            .ToList();
    }

    private static ConsentRecord ToDomain(ConsentRecord row, List<ConsentTransitionRow> transitions) =>
        ConsentRecord.Rehydrate(
            row.Id,
            row.UserId,
            row.CompanyId,
            row.Purpose,
            row.LegalBasis,
            row.TextVersion,
            row.GrantedAtUtc,
            row.Origin,
            row.Status,
            row.RevokedAt,
            row.EvidenceDocumentId,
            transitions.Select(t => t.ToDomain()).ToList());
}
