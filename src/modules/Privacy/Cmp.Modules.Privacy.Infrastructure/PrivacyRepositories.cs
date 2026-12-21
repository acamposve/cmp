using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>Repositorio EF de consentimientos (Doc 13 §2.1). RLS dual en la tabla.</summary>
public sealed class ConsentRepository(PrivacyDbContext dbContext) : IConsentRepository
{
    public async Task<ConsentRecord?> GetByIdAsync(ConsentId id, CancellationToken ct = default) =>
        await dbContext.Consents.FindAsync([id], ct);

    public async Task<ConsentRecord?> GetActiveByUserAndPurposeAsync(
        Guid userId, string purpose, CancellationToken ct = default) =>
        await dbContext.Consents
            .Include(c => c.History)
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Purpose == purpose && c.Status == ConsentStatus.Active, ct);

    public async Task<IReadOnlyList<ConsentRecord>> ListByUserAsync(Guid userId, CancellationToken ct = default) =>
        await dbContext.Consents
            .Include(c => c.History)
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.GrantedAtUtc)
            .ToListAsync(ct);

    public async Task AddAsync(ConsentRecord consent, CancellationToken ct = default)
    {
        await dbContext.Consents.AddAsync(consent, ct);
        foreach (var transition in consent.History)
        {
            await dbContext.ConsentTransitions.AddAsync(ConsentTransitionRow.FromDomain(transition), ct);
        }
    }
}
