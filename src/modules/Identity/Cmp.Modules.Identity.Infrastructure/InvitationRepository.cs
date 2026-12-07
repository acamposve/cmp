using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core del agregado Invitation (Doc 04 §5.1). Multi-tenant: el
/// filtro de tenant (capa 4) lo aplica CmpDbContextBase y RLS lo respalda (capa 5).
/// </summary>
public sealed class InvitationRepository(IdentityDbContext dbContext) : IInvitationRepository
{
    public Task<Invitation?> GetByIdAsync(InvitationId id, CancellationToken ct = default)
        => dbSet().FirstOrDefaultAsync(i => i.Id == id, ct);

    public Task<Invitation?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
        => dbSet().FirstOrDefaultAsync(i => i.TokenHash == tokenHash, ct);

    public Task<bool> HasPendingInvitationAsync(Guid companyId, byte[] emailHash, CancellationToken ct = default)
        => dbSet().AnyAsync(i =>
            i.CompanyId == companyId &&
            i.EmailHash == emailHash &&
            i.Status == InvitationStatus.Pending, ct);

    public Task<int> CountPendingAsync(Guid companyId, CancellationToken ct = default)
        => dbSet().CountAsync(i => i.CompanyId == companyId && i.Status == InvitationStatus.Pending, ct);

    public async Task AddAsync(Invitation invitation, CancellationToken ct = default)
        => await dbSet().AddAsync(invitation, ct);

    public Task UpdateAsync(Invitation invitation, CancellationToken ct = default)
        => Task.FromResult(dbContext.Invitations.Update(invitation));

    private DbSet<Invitation> dbSet() => dbContext.Invitations;
}
