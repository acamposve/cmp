namespace Cmp.Modules.Products.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Products (Doc 06 §5.1, Doc 01 §4.2).
/// Consumido por Subscriptions (validar catálogo antes de suscribir/renovar),
/// Licenses, Authorization (techo de permisos) e Integrations (alcance M2M).
/// Solo lectura: la mutación del catálogo es exclusiva de este módulo.
/// </summary>
public interface IProductsApi
{
    /// <summary>Producto por Id (catálogo global, sin filtro de tenant).</summary>
    Task<ProductSummaryDto?> GetProductByIdAsync(Guid productId, CancellationToken ct = default);

    /// <summary>Producto por código único de plataforma (Doc 06 §2.1 invariante 2).</summary>
    Task<ProductSummaryDto?> GetProductByCodeAsync(string productCode, CancellationToken ct = default);

    /// <summary>Catálogo activo (y no retirado) visible para el consumo comercial.</summary>
    Task<IReadOnlyList<ProductSummaryDto>> ListActiveProductsAsync(CancellationToken ct = default);

    /// <summary>
    /// Claves de capacidades APROBADAS del producto (Doc 06 §4.3): alimentan el techo
    /// de permisos en Authorization (Doc 05 §2.2) y el alcance M2M en Integrations.
    /// Una capacidad PendingApproval o Rejected jamás aparece aquí (Doc 06 §4.3.1).
    /// </summary>
    Task<IReadOnlySet<string>> GetApprovedCapabilitiesAsync(Guid productId, CancellationToken ct = default);

    /// <summary>
    /// Invariante crítico (Doc 06 §4.3.1): responde true SOLO si la capacidad existe
    /// y está Approved. PendingApproval/Rejected/inesistente → false, jamás permitida.
    /// </summary>
    Task<bool> IsCapabilityApprovedAsync(string capabilityKey, CancellationToken ct = default);
}

/// <summary>Resumen de producto para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record ProductSummaryDto(
    Guid Id,
    string Code,
    string Name,
    string Description,
    bool RequiresMfaByDefault,
    string Status,
    DateTimeOffset CreatedAt);

/// <summary>Capacidad aprobada expuesta a Authorization/Integrations (inmutable).</summary>
public sealed record ApprovedCapabilityDto(
    Guid CapabilityId,
    Guid ProductId,
    Guid? ModuleId,
    string CapabilityKey,
    string Name,
    DateTimeOffset ReviewedAt);
