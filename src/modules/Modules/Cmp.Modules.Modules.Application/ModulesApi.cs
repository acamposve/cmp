using Cmp.Modules.Modules.Domain;
using Cmp.Modules.Modules.PublicApi;

namespace Cmp.Modules.Modules.Application;

/// <summary>
/// Implementación del contrato público de solo lectura (Doc 06 §5.1). Catálogo
/// global: sin filtro de tenant (Doc 02 §3.3).
/// </summary>
public sealed class ModulesApi(IModuleRepository modules) : IModulesApi
{
    public async Task<ModuleSummaryDto?> GetModuleByIdAsync(Guid moduleId, CancellationToken ct = default)
    {
        var module = await modules.GetByIdAsync(new ModuleId(moduleId), ct);
        return module is null ? null : Map(module);
    }

    public async Task<IReadOnlyList<ModuleSummaryDto>> ListModulesByProductAsync(Guid productId, CancellationToken ct = default)
    {
        var list = await modules.ListByProductAsync(productId, ct);
        return list.Select(Map).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, bool>> AreModulesActiveAsync(
        IEnumerable<Guid> moduleIds, CancellationToken ct = default)
    {
        var requested = moduleIds.Distinct().ToList();
        var found = await modules.ListByIdsAsync(moduleIds, ct);
        var activeById = found.ToDictionary(m => m.Id.Value, m => m.Status == CommercialStatus.Active);

        // Un módulo inexistente jamás se reporta como activo (Doc 06 §3.2 regla 1).
        return requested.ToDictionary(id => id, id => activeById.TryGetValue(id, out var active) && active);
    }

    private static ModuleSummaryDto Map(Domain.ProductModule module) => new(
        module.Id.Value,
        module.ProductId,
        module.Code.Value,
        module.Name,
        module.Description,
        module.IsCore,
        module.Status.ToString(),
        module.CreatedAt);
}
