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

    /// <summary>
    /// Huella determinista del estado de autorización de la empresa para el producto
    /// (asignaciones, permisos de rol y overrides vigentes). El Sync Digest la usa
    /// como componente del hash y para detectar cambios de permisos (Doc 09 §5.3).
    /// </summary>
    Task<string> GetEffectivePermissionsFingerprintAsync(
        Guid companyId, Guid productId, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>
    /// W4-T7b: nombre del rol asignado a una membresía (claim `role` del JWT,
    /// Doc 04 §4.1). Devuelve el rol del producto reservado cmp-platform si existe
    /// (p. ej. Company Administrator) o el primer rol asignado; null si no hay
    /// asignaciones vigentes.
    /// </summary>
    Task<string?> GetMembershipRoleNameAsync(Guid membershipId, Guid companyId, CancellationToken ct = default);
}

/// <summary>Decisión de evaluación de un permiso puntual (Doc 05 §5.1).</summary>
public sealed record PermissionDecision(bool IsAllowed, string? DenialReason);
