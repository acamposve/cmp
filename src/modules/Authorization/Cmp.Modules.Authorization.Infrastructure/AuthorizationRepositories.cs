using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>Repositorio EF de roles (Doc 05 §2.1). Los roles estándar (company_id
/// NULL) se consultan ignorando el filtro multi-tenant del DbContext.</summary>
public sealed class RoleRepository(AuthorizationDbContext context) : IRoleRepository
{
    public async Task<Role?> GetByIdAsync(RoleId id, CancellationToken ct = default)
    {
        // IgnoreQueryFilters: los roles estándar (company_id NULL) quedan excluidos
        // por el filtro EF; el RLS de la BD ya restringe los personalizados ajenos.
        var role = await context.Roles.IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is not null)
        {
            await LoadPermissionsAsync(role, ct);
        }

        return role;
    }

    public async Task<IReadOnlyList<Role>> ListForCompanyAsync(Guid companyId, CancellationToken ct = default)
    {
        // Estándar (company_id NULL, filtro ignorado) + personalizados propios.
        var standard = await context.Roles.IgnoreQueryFilters()
            .Where(r => r.CompanyId == null)
            .ToListAsync(ct);

        var custom = await context.Roles
            .Where(r => r.CompanyId == companyId)
            .ToListAsync(ct);

        var all = standard.Concat(custom).ToList();
        foreach (var role in all)
        {
            await LoadPermissionsAsync(role, ct);
        }

        return all;
    }

    public async Task<Role?> FindByNameAsync(Guid? companyId, RoleName name, CancellationToken ct = default)
    {
        var role = companyId is null
            ? await context.Roles.IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.CompanyId == null && r.Name == name, ct)
            : await context.Roles
                .FirstOrDefaultAsync(r => r.CompanyId == companyId && r.Name == name, ct);

        return role;
    }

    public async Task AddAsync(Role role, CancellationToken ct = default)
    {
        await context.Roles.AddAsync(role, ct);
        await Task.CompletedTask;
    }

    public async Task UpdateAsync(Role role, CancellationToken ct = default)
    {
        context.Roles.Update(role);
        await Task.CompletedTask;
    }

    public async Task<bool> HasAssignmentsAsync(RoleId id, CancellationToken ct = default)
    {
        return await context.MembershipProductRoles
            .AnyAsync(a => a.RoleId == id, ct);
    }

    public async Task DeleteAsync(Role role, CancellationToken ct = default)
    {
        context.Roles.Remove(role);
        await Task.CompletedTask;
    }

    private async Task LoadPermissionsAsync(Role role, CancellationToken ct)
    {
        var permissions = await context.RolePermissions
            .Where(p => p.RoleId == role.Id)
            .ToListAsync(ct);

        role.AttachPermissions(permissions);
    }
}
