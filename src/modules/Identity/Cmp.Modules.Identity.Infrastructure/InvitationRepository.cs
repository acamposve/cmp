using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core del agregado Invitation (Doc 04 §5.1). Multi-tenant: el
/// filtro de tenant (capa 4) lo aplica CmpDbContextBase y RLS lo respalda (capa 5).
/// </summary>
public sealed class InvitationRepository(
    IdentityDbContext dbContext,
    ITenantContextAccessor tenantAccessor) : IInvitationRepository
{
    public Task<Invitation?> GetByIdAsync(InvitationId id, CancellationToken ct = default)
        => dbSet().FirstOrDefaultAsync(i => i.Id == id, ct);

    /// <summary>
    /// Búsqueda por token opaco (Doc 04 §5.1): el accept es una operación de
    /// onboarding anónima donde el token es la única credencial. Se ejecuta con
    /// bypass RLS auditado (correlation id del contexto) dentro de una transacción
    /// explícita para que el interceptor aplique app.bypass_rls.
    /// </summary>
    public async Task<Invitation?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        new TenantSessionInterceptor(tenantAccessor).ApplyTenantContextForRawSql(
            transaction.GetDbTransaction());
        try
        {
            var invitation = await dbSet()
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(i => i.TokenHash == tokenHash, ct);
            await transaction.CommitAsync(ct);
            return invitation;
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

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
