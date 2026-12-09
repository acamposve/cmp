using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Modules.Domain;

namespace Cmp.Modules.Modules.Application;

/// <summary>Obtiene un módulo por Id (Doc 06 §5.2).</summary>
public sealed class GetModuleByIdQueryHandler(IModuleRepository modules)
    : IQueryHandler<GetModuleByIdQuery, ModuleResponse?>
{
    public async Task<Result<ModuleResponse?>> Handle(GetModuleByIdQuery query, CancellationToken cancellationToken)
    {
        var module = await modules.GetByIdAsync(new ModuleId(query.ModuleId), cancellationToken);
        return Result.Success<ModuleResponse?>(module is null ? null : module.Map());
    }
}

/// <summary>Lista los módulos de un producto (Doc 06 §5.2).</summary>
public sealed class ListModulesByProductQueryHandler(IModuleRepository modules)
    : IQueryHandler<ListModulesByProductQuery, IReadOnlyList<ModuleResponse>>
{
    public async Task<Result<IReadOnlyList<ModuleResponse>>> Handle(ListModulesByProductQuery query, CancellationToken cancellationToken)
    {
        var list = await modules.ListByProductAsync(query.ProductId, cancellationToken);
        return Result.Success<IReadOnlyList<ModuleResponse>>(list.Select(item => item.Map()).ToList());
    }
}

public static class ModuleResponseMapper
{
    public static ModuleResponse Map(this ProductModule productModule) => new(
        productModule.Id.Value,
        productModule.ProductId,
        productModule.Code.Value,
        productModule.Name,
        productModule.Description,
        productModule.IsCore,
        productModule.Status.ToString(),
        productModule.CreatedAt);
}
