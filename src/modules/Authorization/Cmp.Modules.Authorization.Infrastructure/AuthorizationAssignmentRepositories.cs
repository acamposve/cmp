using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>Repositorio EF de asignaciones de rol por producto (Doc 05 §7.4).</summary>
public sealed class MembershipProductRoleRepository(AuthorizationDbContext context) : IMembershipProductRoleRepository
{
    public Task<MembershipProductRole?> GetByMembershipAndProductAsync(
        Guid membershipId, ProductId productId, CancellationToken ct = default)
        => context.MembershipProductRoles.FirstOrDefaultAsync(
            a => a.MembershipId == membershipId && a.ProductId == productId, ct);

    public async Task<IReadOnlyList<MembershipProductRole>> ListByMembershipAsync(Guid membershipId, CancellationToken ct = default)
        => await context.MembershipProductRoles
            .Where(a => a.MembershipId == membershipId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<MembershipProductRole>> ListByRoleAsync(RoleId roleId, CancellationToken ct = default)
        => await context.MembershipProductRoles
            .Where(a => a.RoleId == roleId)
            .ToListAsync(ct);

    public async Task AddAsync(MembershipProductRole assignment, CancellationToken ct = default)
    {
        await context.MembershipProductRoles.AddAsync(assignment, ct);
        await Task.CompletedTask;
    }

    public async Task RemoveAsync(MembershipProductRole assignment, CancellationToken ct = default)
    {
        context.MembershipProductRoles.Remove(assignment);
        await Task.CompletedTask;
    }
}

/// <summary>Repositorio EF de overrides de permisos (Doc 05 §7.5).</summary>
public sealed class MembershipPermissionOverrideRepository(AuthorizationDbContext context)
    : IMembershipPermissionOverrideRepository
{
    public Task<MembershipPermissionOverride?> GetByIdAsync(MembershipPermissionOverrideId id, CancellationToken ct = default)
        => context.MembershipPermissionOverrides.FirstOrDefaultAsync(o => o.Id == id, ct);

    public async Task<IReadOnlyList<MembershipPermissionOverride>> ListVigentByMembershipAsync(
        Guid membershipId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        // La vigencia se filtra en memoria con IsVigent(now): la expiración es
        // automática en tiempo de evaluación, sin jobs de limpieza (Doc 05 §2.2).
        var all = await context.MembershipPermissionOverrides
            .Where(o => o.MembershipId == membershipId)
            .ToListAsync(ct);

        return all.Where(o => o.IsVigent(nowUtc)).ToList();
    }

    public async Task AddAsync(MembershipPermissionOverride overrideEntity, CancellationToken ct = default)
    {
        await context.MembershipPermissionOverrides.AddAsync(overrideEntity, ct);
        await Task.CompletedTask;
    }

    public async Task RemoveAsync(MembershipPermissionOverride overrideEntity, CancellationToken ct = default)
    {
        context.MembershipPermissionOverrides.Remove(overrideEntity);
        await Task.CompletedTask;
    }
}
