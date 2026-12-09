namespace Cmp.Modules.Modules.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Modules (Doc 06 §5.1, Doc 01 §4.2).
/// Consumido por Subscriptions (validar que el módulo esté comercialmente activo
/// antes de suscribir/renovar), Licenses y Authorization. Solo lectura.
/// </summary>
public interface IModulesApi
{
    /// <summary>Módulo por Id (catálogo global, sin filtro de tenant).</summary>
    Task<ModuleSummaryDto?> GetModuleByIdAsync(Guid moduleId, CancellationToken ct = default);

    /// <summary>Módulos de un producto (Doc 06 §5.1).</summary>
    Task<IReadOnlyList<ModuleSummaryDto>> ListModulesByProductAsync(Guid productId, CancellationToken ct = default);

    /// <summary>
    /// Verificación atómica de actividad comercial de varios módulos (Doc 06 §5.1):
    /// consumida por Subscriptions antes de suscribir/renovar (bloqueo de contrataciones
    /// sobre módulos Retired/Deprecated, Doc 06 §3.2 regla 1).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, bool>> AreModulesActiveAsync(IEnumerable<Guid> moduleIds, CancellationToken ct = default);
}

/// <summary>Resumen de módulo para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record ModuleSummaryDto(
    Guid Id,
    Guid ProductId,
    string Code,
    string Name,
    string Description,
    bool IsCore,
    string Status,
    DateTimeOffset CreatedAt);
