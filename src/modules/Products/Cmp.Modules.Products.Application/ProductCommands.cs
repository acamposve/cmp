using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Products.Application;

/// <summary>Registra un producto en el catálogo global (Doc 06 §5.2, actor CMP Admin Full).</summary>
public sealed record RegisterProductCommand(
    string Code,
    string Name,
    string? Description,
    bool RequiresMfaByDefault) : ICommand<Guid>;

/// <summary>Actualiza los datos comerciales de un producto (Doc 06 §5.2, CMP Admin Full).</summary>
public sealed record UpdateProductCommand(
    Guid ProductId,
    string Name,
    string? Description,
    bool RequiresMfaByDefault) : ICommand;

/// <summary>Deprecación comercial del producto (motivo obligatorio, Doc 06 §3.2).</summary>
public sealed record DeprecateProductCommand(
    Guid ProductId,
    string Reason) : ICommand;

/// <summary>Retiro comercial irreversible (motivo obligatorio, Doc 06 §3.2, CMP Admin Full).</summary>
public sealed record RetireProductCommand(
    Guid ProductId,
    string Reason) : ICommand;

/// <summary>Obtiene un producto por Id (Doc 06 §5.2).</summary>
public sealed record GetProductByIdQuery(Guid ProductId) : IQuery<ProductResponse?>;

/// <summary>Obtiene un producto por código único (Doc 06 §5.2).</summary>
public sealed record GetProductByCodeQuery(string ProductCode) : IQuery<ProductResponse?>;

/// <summary>Lista el catálogo activo (Doc 06 §5.2: lectura pública autenticada).</summary>
public sealed record ListActiveProductsQuery : IQuery<IReadOnlyList<ProductResponse>>;

/// <summary>Respuesta de consulta de producto.</summary>
public sealed record ProductResponse(
    Guid Id,
    string Code,
    string Name,
    string Description,
    bool RequiresMfaByDefault,
    string Status,
    DateTimeOffset CreatedAt);
