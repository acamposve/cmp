using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Authorization.PublicApi;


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
public sealed class AuthorizationApi(IAuthorizationEvaluationService evaluation) : IAuthorizationApi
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
}
