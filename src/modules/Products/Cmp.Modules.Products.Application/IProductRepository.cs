using Cmp.Modules.Products.Domain;

namespace Cmp.Modules.Products.Application;

/// <summary>
/// Repositorio del catálogo global de productos (Doc 01 §4.1). Sin filtro de
/// tenant: el catálogo es global de plataforma (Doc 02 §3.3, Doc 06 §5.2 nota).
/// </summary>
public interface IProductRepository
{
    Task<Product?> GetByIdAsync(ProductId id, CancellationToken ct = default);

    Task<Product?> GetByCodeAsync(ProductCode code, CancellationToken ct = default);

    Task<bool> ExistsByCodeAsync(ProductCode code, CancellationToken ct = default);

    Task<IReadOnlyList<Product>> ListActiveAsync(CancellationToken ct = default);

    Task AddAsync(Product product, CancellationToken ct = default);
}

/// <summary>
/// Repositorio del agregado ProductCapability (Doc 06 §4). La unicidad de la clave
/// canónica se garantiza con el índice único <c>ux_capabilities_key</c> (Doc 02 §3.3).
/// </summary>
public interface IProductCapabilityRepository
{
    Task<ProductCapability?> GetByIdAsync(CapabilityId id, CancellationToken ct = default);

    Task<ProductCapability?> GetByKeyAsync(string capabilityKey, CancellationToken ct = default);

    Task<bool> ExistsByKeyAsync(string capabilityKey, CancellationToken ct = default);

    Task<IReadOnlyList<ProductCapability>> ListByProductAsync(ProductId productId, CancellationToken ct = default);

    Task<IReadOnlyList<ProductCapability>> ListApprovedByProductAsync(ProductId productId, CancellationToken ct = default);

    Task AddAsync(ProductCapability capability, CancellationToken ct = default);
}
