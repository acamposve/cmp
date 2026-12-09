using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Modules.Application;

/// <summary>Registra un módulo de producto (Doc 06 §5.2, actor CMP Admin Full).</summary>
public sealed record RegisterProductModuleCommand(
    Guid ProductId,
    string Code,
    string Name,
    string? Description,
    bool IsCore) : ICommand<Guid>;

/// <summary>Actualiza los datos comerciales de un módulo (Doc 06 §5.2).</summary>
public sealed record UpdateProductModuleCommand(
    Guid ModuleId,
    string Name,
    string? Description,
    bool IsCore) : ICommand;

/// <summary>Deprecación comercial del módulo (motivo obligatorio, Doc 06 §3.2).</summary>
public sealed record DeprecateProductModuleCommand(
    Guid ModuleId,
    string Reason) : ICommand;

/// <summary>
/// Retiro comercial irreversible del módulo (Doc 06 §3.2, CMP Admin Full). El
/// agregado rechaza el retiro de un módulo core activo sin retirar el producto.
/// </summary>
public sealed record RetireProductModuleCommand(
    Guid ModuleId,
    string Reason) : ICommand;

/// <summary>Obtiene un módulo por Id (Doc 06 §5.2).</summary>
public sealed record GetModuleByIdQuery(Guid ModuleId) : IQuery<ModuleResponse?>;

/// <summary>Lista los módulos de un producto (Doc 06 §5.2).</summary>
public sealed record ListModulesByProductQuery(Guid ProductId) : IQuery<IReadOnlyList<ModuleResponse>>;

/// <summary>Respuesta de consulta de módulo.</summary>
public sealed record ModuleResponse(
    Guid Id,
    Guid ProductId,
    string Code,
    string Name,
    string Description,
    bool IsCore,
    string Status,
    DateTimeOffset CreatedAt);
