using Cmp.Modules.Modules.Application;
using Cmp.Modules.Modules.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Modules.Infrastructure;

/// <summary>
/// Repositorio EF Core del catálogo global de módulos (Doc 01 §4.1). Sin filtro de
/// tenant (Doc 02 §3.3). La referencia a products es lógica por UUID v7 (Doc 02 R8).
/// </summary>
public sealed class ModuleRepository(ModulesDbContext dbContext) : IModuleRepository
{
    public async Task<ProductModule?> GetByIdAsync(ModuleId id, CancellationToken ct = default)
        => await dbContext.Modules.FirstOrDefaultAsync(m => m.Id == id, ct);

    public async Task<bool> ExistsByProductAndCodeAsync(Guid productId, ModuleCode code, CancellationToken ct = default)
        => await dbContext.Modules.AnyAsync(m => m.ProductId == productId && m.Code == code, ct);

    public async Task<IReadOnlyList<ProductModule>> ListByProductAsync(Guid productId, CancellationToken ct = default)
        => await dbContext.Modules
            .Where(m => m.ProductId == productId)
            .OrderBy(m => m.Code)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProductModule>> ListByIdsAsync(IEnumerable<Guid> moduleIds, CancellationToken ct = default)
    {
        var ids = moduleIds.ToList();
        return await dbContext.Modules
            .Where(m => ids.Contains(m.Id.Value))
            .ToListAsync(ct);
    }

    public async Task AddAsync(ProductModule productModule, CancellationToken ct = default)
        => await dbContext.Modules.AddAsync(productModule, ct);
}
