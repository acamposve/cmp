using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core del agregado GlobalUser (Doc 01 §4.1). Las tablas de
/// identidad son GLOBALES (sin RLS): el acceso se realiza por id o email_hash.
/// </summary>
public sealed class GlobalUserRepository(
    IdentityDbContext dbContext,
    ITenantContextAccessor tenantAccessor) : IGlobalUserRepository
{
    public async Task<GlobalUser?> GetByIdAsync(UserId id, CancellationToken ct = default)
    {
        var user = await dbSet().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return null;
        }

        // Carga de membresías con bypass RLS auditado (el select-context valida la
        // membresía activa del usuario en la empresa objetivo, Doc 04 §6.2).
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        new TenantSessionInterceptor(tenantAccessor).ApplyTenantContextForRawSql(
            transaction.GetDbTransaction());
        try
        {
            await dbContext.Entry(user).Collection(u => u.Memberships).Query()
                .IgnoreQueryFilters().LoadAsync(ct);
            await dbContext.Entry(user).Collection(u => u.Sessions).LoadAsync(ct);
            // W4-T7b: los factores MFA forman parte del agregado; sin cargarlos el
            // login nunca exigía el desafío de un factor ya inscrito (Doc 04 §6.4).
            await dbContext.Entry(user).Collection(u => u.MfaFactors).LoadAsync(ct);
            await transaction.CommitAsync(ct);
            return user;
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    /// <summary>
    /// Búsqueda por email_hash (Doc 04 §6.1): el login es una operación global
    /// (sin contexto de empresa). Las membresías del usuario se leen con bypass
    /// RLS auditado dentro de una transacción explícita (el interceptor aplica
    /// app.bypass_rls cuando el contexto es de plataforma) y sin filtro de tenant.
    /// </summary>
    public async Task<GlobalUser?> GetByEmailHashAsync(byte[] emailHash, CancellationToken ct = default)
    {
        var user = await dbSet().FirstOrDefaultAsync(u => u.EmailHash == emailHash, ct);
        if (user is null)
        {
            return null;
        }

        // Login global (Doc 04 §6.1): lectura de membresías con bypass RLS auditado.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        new TenantSessionInterceptor(tenantAccessor).ApplyTenantContextForRawSql(
            transaction.GetDbTransaction());
        try
        {
            await dbContext.Entry(user).Collection(u => u.Memberships).Query()
                .IgnoreQueryFilters().LoadAsync(ct);
            await dbContext.Entry(user).Collection(u => u.Sessions).LoadAsync(ct);
            // W4-T7b: los factores MFA forman parte del agregado; sin cargarlos el
            // login nunca exigía el desafío de un factor ya inscrito (Doc 04 §6.4).
            await dbContext.Entry(user).Collection(u => u.MfaFactors).LoadAsync(ct);
            await transaction.CommitAsync(ct);
            return user;
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    public Task<bool> ExistsByEmailHashAsync(byte[] emailHash, CancellationToken ct = default)
        => dbSet().AnyAsync(u => u.EmailHash == emailHash, ct);

    public Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default)
        => dbContext.CompanyMemberships.CountAsync(m => m.CompanyId == companyId && m.Status == MembershipStatus.Active, ct);

    public async Task<IReadOnlyList<CompanyMembership>> ListActiveMembersAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.CompanyMemberships
            .Where(m => m.CompanyId == companyId && m.Status == MembershipStatus.Active)
            .ToListAsync(ct);

    public async Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default)
    {
        // Contadores globales para el dashboard (Doc 15 §5.2): solo lectura, sin PII.
        var total = await dbContext.Users.CountAsync(ct);
        var active = await dbContext.Users.CountAsync(u => u.Status == UserStatus.Active, ct);
        return (total, active);
    }

    public async Task AddAsync(GlobalUser user, CancellationToken ct = default)
        => await dbSet().AddAsync(user, ct);

    public Task UpdateAsync(GlobalUser user, CancellationToken ct = default)
    {
        dbSet().Update(user);
        return Task.CompletedTask;
    }

    private DbSet<GlobalUser> dbSet() => dbContext.Users;
}
