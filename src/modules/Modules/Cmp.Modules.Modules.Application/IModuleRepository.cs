using Cmp.Modules.Modules.Domain;

namespace Cmp.Modules.Modules.Application;

/// <summary>
/// Repositorio del catálogo global de módulos (Doc 01 §4.1). Sin filtro de tenant:
/// el catálogo es global de plataforma (Doc 02 §3.3).
/// </summary>
public interface IModuleRepository
{
    Task<ProductModule?> GetByIdAsync(ModuleId id, CancellationToken ct = default);

    Task<bool> ExistsByProductAndCodeAsync(Guid productId, ModuleCode code, CancellationToken ct = default);

    Task<IReadOnlyList<ProductModule>> ListByProductAsync(Guid productId, CancellationToken ct = default);

    Task<IReadOnlyList<ProductModule>> ListByIdsAsync(IEnumerable<Guid> moduleIds, CancellationToken ct = default);

    Task AddAsync(ProductModule productModule, CancellationToken ct = default);
}
