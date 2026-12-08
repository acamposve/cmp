using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core del agregado GlobalUser (Doc 01 §4.1). Las tablas de
/// identidad son GLOBALES (sin RLS): el acceso se realiza por id o email_hash.
/// </summary>
public sealed class GlobalUserRepository(IdentityDbContext dbContext) : IGlobalUserRepository
{
    public Task<GlobalUser?> GetByIdAsync(UserId id, CancellationToken ct = default)
        => dbSet().FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<GlobalUser?> GetByEmailHashAsync(byte[] emailHash, CancellationToken ct = default)
        => dbSet().FirstOrDefaultAsync(u => u.EmailHash == emailHash, ct);

    public Task<bool> ExistsByEmailHashAsync(byte[] emailHash, CancellationToken ct = default)
        => dbSet().AnyAsync(u => u.EmailHash == emailHash, ct);

    public Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default)
        => dbContext.CompanyMemberships.CountAsync(m => m.CompanyId == companyId && m.Status == MembershipStatus.Active, ct);

    public async Task AddAsync(GlobalUser user, CancellationToken ct = default)
        => await dbSet().AddAsync(user, ct);

    public Task UpdateAsync(GlobalUser user, CancellationToken ct = default)
    {
        dbSet().Update(user);
        return Task.CompletedTask;
    }

    private DbSet<GlobalUser> dbSet() => dbContext.Users;
}
