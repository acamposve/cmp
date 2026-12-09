using Cmp.Modules.Products.Domain;
using Cmp.Modules.Products.PublicApi;

namespace Cmp.Modules.Products.Application;

/// <summary>
/// Implementación del contrato público de solo lectura (Doc 06 §5.1). Catálogo
/// global: sin filtro de tenant (Doc 02 §3.3). Las capacidades expuestas son
/// EXCLUSIVAMENTE las Approved (Doc 06 §4.3.1 invariante crítico).
/// </summary>
public sealed class ProductsApi(
    IProductRepository products,
    IProductCapabilityRepository capabilities) : IProductsApi
{
    public async Task<ProductSummaryDto?> GetProductByIdAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await products.GetByIdAsync(new ProductId(productId), ct);
        return product is null ? null : Map(product);
    }

    public async Task<ProductSummaryDto?> GetProductByCodeAsync(string productCode, CancellationToken ct = default)
    {
        var code = ProductCode.Create(productCode);
        if (code is null)
        {
            return null;
        }

        var product = await products.GetByCodeAsync(code, ct);
        return product is null ? null : Map(product);
    }

    public async Task<IReadOnlyList<ProductSummaryDto>> ListActiveProductsAsync(CancellationToken ct = default)
    {
        var list = await products.ListActiveAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task<IReadOnlySet<string>> GetApprovedCapabilitiesAsync(Guid productId, CancellationToken ct = default)
    {
        var approved = await capabilities.ListApprovedByProductAsync(new ProductId(productId), ct);
        return approved.Select(c => c.CapabilityKey).ToHashSet();
    }

    public async Task<bool> IsCapabilityApprovedAsync(string capabilityKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(capabilityKey))
        {
            return false;
        }

        var capability = await capabilities.GetByKeyAsync(capabilityKey, ct);
        // Invariante crítico (Doc 06 §4.3.1): solo Approved es permitida.
        return capability is { ApprovalStatus: Domain.CapabilityApprovalStatus.Approved };
    }

    private static ProductSummaryDto Map(Product product) => new(
        product.Id.Value,
        product.Code.Value,
        product.Name,
        product.Description,
        product.RequiresMfaByDefault,
        product.Status.ToString(),
        product.CreatedAt);
}
