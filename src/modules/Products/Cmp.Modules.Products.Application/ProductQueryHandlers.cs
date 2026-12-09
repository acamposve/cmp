using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Products.Domain;

namespace Cmp.Modules.Products.Application;

/// <summary>Obtiene un producto por Id (Doc 06 §5.2).</summary>
public sealed class GetProductByIdQueryHandler(IProductRepository products)
    : IQueryHandler<GetProductByIdQuery, ProductResponse?>
{
    public async Task<Result<ProductResponse?>> Handle(GetProductByIdQuery query, CancellationToken cancellationToken)
    {
        var product = await products.GetByIdAsync(new ProductId(query.ProductId), cancellationToken);
        return Result.Success<ProductResponse?>(product is null ? null : product.Map());
    }
}

/// <summary>Obtiene un producto por código único (Doc 06 §5.2).</summary>
public sealed class GetProductByCodeQueryHandler(IProductRepository products)
    : IQueryHandler<GetProductByCodeQuery, ProductResponse?>
{
    public async Task<Result<ProductResponse?>> Handle(GetProductByCodeQuery query, CancellationToken cancellationToken)
    {
        var code = ProductCode.Create(query.ProductCode);
        if (code is null)
        {
            return Result.Failure<ProductResponse?>(Error.Validation(
                "Products.Code.Invalid", "El código de producto no cumple el formato canónico."));
        }

        var product = await products.GetByCodeAsync(code, cancellationToken);
        return Result.Success<ProductResponse?>(product is null ? null : product.Map());
    }
}

/// <summary>Lista el catálogo activo (Doc 06 §5.2: lectura pública autenticada).</summary>
public sealed class ListActiveProductsQueryHandler(IProductRepository products)
    : IQueryHandler<ListActiveProductsQuery, IReadOnlyList<ProductResponse>>
{
    public async Task<Result<IReadOnlyList<ProductResponse>>> Handle(ListActiveProductsQuery query, CancellationToken cancellationToken)
    {
        var productsList = await products.ListActiveAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ProductResponse>>(
            productsList.Select(p => p.Map()).ToList());
    }
}

/// <summary>Lista las capacidades de un producto (Doc 06 §5.2).</summary>
public sealed class ListCapabilitiesQueryHandler(IProductCapabilityRepository capabilities)
    : IQueryHandler<ListCapabilitiesQuery, IReadOnlyList<CapabilityResponse>>
{
    public async Task<Result<IReadOnlyList<CapabilityResponse>>> Handle(ListCapabilitiesQuery query, CancellationToken cancellationToken)
    {
        var list = await capabilities.ListByProductAsync(new ProductId(query.ProductId), cancellationToken);
        return Result.Success<IReadOnlyList<CapabilityResponse>>(
            list.Select(item => item.Map()).ToList());
    }
}

public static class ProductResponseMapper
{
    public static ProductResponse Map(this Product product) => new(
        product.Id.Value,
        product.Code.Value,
        product.Name,
        product.Description,
        product.RequiresMfaByDefault,
        product.Status.ToString(),
        product.CreatedAt);

    public static CapabilityResponse Map(this ProductCapability capability) => new(
        capability.Id.Value,
        capability.ProductId.Value,
        capability.ModuleId,
        capability.CapabilityKey,
        capability.Name,
        capability.Description,
        capability.ApprovalStatus.ToString(),
        capability.RequestedByProductId,
        capability.ReviewedByAdminId,
        capability.ReviewedAt,
        capability.ReviewReason);
}
