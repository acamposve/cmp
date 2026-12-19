using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Authorization.PublicApi;
using Microsoft.EntityFrameworkCore;


namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>
/// Adaptador inicial de IContractedCapabilitiesProvider (Doc 05 §5.1). Hasta que
/// Subscriptions/Products existan (Wave 2), concede el catálogo completo como
/// techo (modo permisivo controlado); la evaluación sigue exigiendo rol u override.
/// </summary>
public sealed class UnlimitedContractedCapabilitiesProvider : IContractedCapabilitiesProvider
{
    public Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        // Techo ilimitado inicial: cualquier clave canónica está "contratada".
        IReadOnlySet<PermissionKey> unlimited = new UnlimitedSet();
        return Task.FromResult(unlimited);
    }

    /// <summary>Conjunto que contiene cualquier clave de permiso (techo ilimitado inicial).</summary>
    private sealed class UnlimitedSet : IReadOnlySet<PermissionKey>
    {
        public int Count => int.MaxValue;

        public bool Contains(PermissionKey item) => item is not null;

        public bool IsProperSubsetOf(IEnumerable<PermissionKey> other) => true;

        public bool IsProperSupersetOf(IEnumerable<PermissionKey> other) => false;

        public bool IsSubsetOf(IEnumerable<PermissionKey> other) => true;

        public bool IsSupersetOf(IEnumerable<PermissionKey> other) => false;

        public bool Overlaps(IEnumerable<PermissionKey> other) => true;

        public bool SetEquals(IEnumerable<PermissionKey> other) => false;

        public IEnumerator<PermissionKey> GetEnumerator()
        {
            yield break;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>
/// Implementación de IAuthorizationApi (Doc 05 §5.1) sobre el servicio de
/// evaluación central. Fuente de verdad de permisos para toda la plataforma.
/// </summary>
public sealed class AuthorizationApi(
    IAuthorizationEvaluationService evaluation,
    AuthorizationDbContext dbContext) : IAuthorizationApi
{
    public Task<PermissionDecision> EvaluatePermissionAsync(
        Guid membershipId, Guid productId, string permissionKey, CancellationToken ct = default)
    {
        var permission = PermissionKey.Create(permissionKey);
        if (permission is null)
        {
            return Task.FromResult(new PermissionDecision(false, "permission_key_invalid"));
        }

        return evaluation.EvaluatePermissionAsync(membershipId, productId, permission, ct);
    }

    public async Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(
        Guid membershipId, Guid productId, CancellationToken ct = default)
    {
        var effective = await evaluation.GetEffectivePermissionsAsync(membershipId, productId, ct);
        return effective.Select(k => k.Value).ToHashSet();
    }

    public async Task<string> GetEffectivePermissionsFingerprintAsync(
        Guid companyId, Guid productId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var product = new ProductId(productId);

        // Asignaciones del producto en la empresa (RLS/EF permiten el contexto de
        // plataforma que fija el Sync Digest antes de consultar).
        var assignments = await dbContext.MembershipProductRoles
            .Where(a => a.CompanyId == companyId && a.ProductId == product)
            .ToListAsync(ct);

        var membershipIds = assignments.Select(a => a.MembershipId).ToHashSet();
        var overrides = (await dbContext.MembershipPermissionOverrides
                .Where(o => o.CompanyId == companyId)
                .ToListAsync(ct))
            .Where(o => membershipIds.Contains(o.MembershipId))
            .ToList();

        var roleIds = assignments.Select(a => a.RoleId).ToHashSet();
        // role_permissions no es multi-tenant: se filtra por los roles asignados.
        var rolePermissions = (await dbContext.RolePermissions.ToListAsync(ct))
            .Where(p => roleIds.Contains(p.RoleId))
            .ToList();

        return EffectivePermissionsFingerprint.Compute(
            assignments, rolePermissions, overrides, nowUtc);
    }
}
