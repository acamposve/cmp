using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Authorization.PublicApi;

namespace Cmp.Modules.Authorization.Application;

/// <summary>
/// Servicio de evaluación central de permisos (Doc 05 §4.2). Orquesta repositorios,
/// techo del plan y el resolvedor determinista del dominio. Implementado en
/// Infrastructure; expuesto por IAuthorizationApi.
/// </summary>
public interface IAuthorizationEvaluationService
{
    Task<IReadOnlySet<PermissionKey>> GetEffectivePermissionsAsync(
        Guid membershipId, Guid productId, CancellationToken ct = default);

    Task<PermissionDecision> EvaluatePermissionAsync(
        Guid membershipId, Guid productId, PermissionKey permission, CancellationToken ct = default);
}
