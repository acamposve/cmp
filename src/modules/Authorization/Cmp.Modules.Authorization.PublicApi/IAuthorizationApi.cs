namespace Cmp.Modules.Authorization.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Authorization (Doc 05 §5.1, Doc 01 §4.4).
/// Fuente de verdad de la evaluación central de permisos (Doc 05 §4.2). Usa claves
/// de permiso como string canónico para no exponer el dominio interno.
/// </summary>
public interface IAuthorizationApi
{
    /// <summary>
    /// Evalúa un permiso puntual (Deny-overrides + techo del plan, Doc 05 §2.2).
    /// El parámetro productId filtra directamente por las capacidades contratadas
    /// de ese producto, manteniendo simetría con GetEffectivePermissionsAsync.
    /// </summary>
    Task<PermissionDecision> EvaluatePermissionAsync(
        Guid membershipId, Guid productId, string permissionKey, CancellationToken ct = default);

    /// <summary>Devuelve el conjunto de permisos efectivos (claves canónicas) de una membresía.</summary>
    Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(
        Guid membershipId, Guid productId, CancellationToken ct = default);
}

/// <summary>Decisión de evaluación de un permiso puntual (Doc 05 §5.1).</summary>
public sealed record PermissionDecision(bool IsAllowed, string? DenialReason);
