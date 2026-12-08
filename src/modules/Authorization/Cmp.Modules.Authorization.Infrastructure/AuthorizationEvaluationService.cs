using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.PublicApi;
using Cmp.Modules.Authorization.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>
/// Servicio de evaluación central (Doc 05 §4.2): orquesta rol principal, overrides
/// vigentes, techo del plan y el resolvedor determinista del dominio (§2.2).
/// </summary>
public sealed class AuthorizationEvaluationService(
    AuthorizationDbContext context,
    IContractedCapabilitiesProvider capabilities) : IAuthorizationEvaluationService
{
    public async Task<IReadOnlySet<PermissionKey>> GetEffectivePermissionsAsync(
        Guid membershipId, Guid productId, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;

        // PermisosRolPrincipal: rol principal de la membresía para el producto.
        var assignment = await context.MembershipProductRoles.FirstOrDefaultAsync(
            a => a.MembershipId == membershipId && a.ProductId == new ProductId(productId), ct);

        var rolePermissions = new HashSet<PermissionKey>();
        Guid companyId = assignment?.CompanyId ?? Guid.Empty;

        if (assignment is not null)
        {
            var role = await context.Roles.IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.Id == assignment.RoleId, ct);

            if (role is not null)
            {
                var grants = await context.RolePermissions
                    .Where(p => p.RoleId == role.Id)
                    .ToListAsync(ct);

                rolePermissions = grants.Select(p => p.Permission).ToHashSet();
            }
        }

        // Overrides vigentes (expiración automática en evaluación, invariante 2).
        var overrides = await context.MembershipPermissionOverrides
            .Where(o => o.MembershipId == membershipId)
            .ToListAsync(ct);

        // Techo del plan (invariante 3).
        var contracted = await capabilities.GetContractedCapabilitiesAsync(companyId, productId, ct);

        return EffectivePermissionResolver.Resolve(rolePermissions, overrides, contracted, now);
    }

    /// <summary>Evalúa un permiso puntual con motivo de denegación (Doc 05 §5.1).</summary>
    public async Task<PermissionDecision> EvaluatePermissionAsync(
        Guid membershipId, Guid productId, PermissionKey permission, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;

        var assignment = await context.MembershipProductRoles.FirstOrDefaultAsync(
            a => a.MembershipId == membershipId && a.ProductId == new ProductId(productId), ct);

        var rolePermissions = new HashSet<PermissionKey>();
        if (assignment is not null)
        {
            var grants = await context.RolePermissions
                .Where(p => p.RoleId == assignment.RoleId)
                .ToListAsync(ct);

            rolePermissions = grants.Select(p => p.Permission).ToHashSet();
        }

        var overrides = await context.MembershipPermissionOverrides
            .Where(o => o.MembershipId == membershipId)
            .ToListAsync(ct);

        var companyId = assignment?.CompanyId ?? Guid.Empty;
        var contracted = await capabilities.GetContractedCapabilitiesAsync(companyId, productId, ct);

        var (isAllowed, denialReason) = EffectivePermissionResolver.Evaluate(permission, rolePermissions, overrides, contracted, now);
        return new PermissionDecision(isAllowed, denialReason);
    }
}
