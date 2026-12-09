using Cmp.Modules.Products.Application;
using Cmp.Modules.Products.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Products.Infrastructure;

/// <summary>
/// Repositorio EF Core del catálogo global de productos (Doc 01 §4.1). Sin filtro
/// de tenant: el catálogo es global de plataforma (Doc 02 §3.3).
/// </summary>
public sealed class ProductRepository(ProductsDbContext dbContext) : IProductRepository
{
    public async Task<Product?> GetByIdAsync(ProductId id, CancellationToken ct = default)
        => await dbContext.Products.FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<Product?> GetByCodeAsync(ProductCode code, CancellationToken ct = default)
        => await dbContext.Products.FirstOrDefaultAsync(p => p.Code == code, ct);

    public async Task<bool> ExistsByCodeAsync(ProductCode code, CancellationToken ct = default)
        => await dbContext.Products.AnyAsync(p => p.Code == code, ct);

    public async Task<IReadOnlyList<Product>> ListActiveAsync(CancellationToken ct = default)
        => await dbContext.Products
            .Where(p => p.Status == CommercialStatus.Active)
            .OrderBy(p => p.Code)
            .ToListAsync(ct);

    public async Task AddAsync(Product product, CancellationToken ct = default)
        => await dbContext.Products.AddAsync(product, ct);
}

/// <summary>
/// Repositorio EF Core del agregado ProductCapability (Doc 06 §4). Unicidad de la
/// clave canónica respaldada por ux_capabilities_key (Doc 02 §3.3).
/// </summary>
public sealed class ProductCapabilityRepository(ProductsDbContext dbContext) : IProductCapabilityRepository
{
    public async Task<ProductCapability?> GetByIdAsync(CapabilityId id, CancellationToken ct = default)
        => await dbContext.Capabilities.FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<ProductCapability?> GetByKeyAsync(string capabilityKey, CancellationToken ct = default)
        => await dbContext.Capabilities.FirstOrDefaultAsync(c => c.CapabilityKey == capabilityKey, ct);

    public async Task<bool> ExistsByKeyAsync(string capabilityKey, CancellationToken ct = default)
        => await dbContext.Capabilities.AnyAsync(c => c.CapabilityKey == capabilityKey, ct);

    public async Task<IReadOnlyList<ProductCapability>> ListByProductAsync(ProductId productId, CancellationToken ct = default)
        => await dbContext.Capabilities
            .Where(c => c.ProductId == productId)
            .OrderBy(c => c.CapabilityKey)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProductCapability>> ListApprovedByProductAsync(ProductId productId, CancellationToken ct = default)
        => await dbContext.Capabilities
            .Where(c => c.ProductId == productId && c.ApprovalStatus == CapabilityApprovalStatus.Approved)
            .OrderBy(c => c.CapabilityKey)
            .ToListAsync(ct);

    public async Task AddAsync(ProductCapability capability, CancellationToken ct = default)
        => await dbContext.Capabilities.AddAsync(capability, ct);
}
