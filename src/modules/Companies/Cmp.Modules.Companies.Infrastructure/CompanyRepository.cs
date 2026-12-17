using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Application;
using Cmp.Modules.Companies.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Companies.Infrastructure;

/// <summary>
/// Repositorio EF Core del agregado Company (Doc 01 §4.1). El filtro de tenant
/// (capa 4) lo aplica CmpDbContextBase; RLS de PostgreSQL lo respalda (capa 5).
/// </summary>
public sealed class CompanyRepository(CompaniesDbContext dbContext) : ICompanyRepository
{
    public async Task<Company?> GetByIdAsync(CompanyId id, CancellationToken ct = default)
        => await dbSet().FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<bool> ExistsByTaxIdentificationAsync(TaxIdentification taxId, CancellationToken ct = default)
        => await dbSet().AnyAsync(c => c.TaxIdentification.Value == taxId.Value, ct);

    public async Task AddAsync(Company company, CancellationToken ct = default)
        => await dbSet().AddAsync(company, ct);

    public async Task<IReadOnlyList<Company>> ListAsync(
        CompanyStatus? status, string? searchText, int page, int pageSize, CancellationToken ct = default)
    {
        var query = dbSet().AsNoTracking().AsQueryable();

        if (status is { } statusValue)
        {
            query = query.Where(c => c.Status == statusValue);
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            var pattern = $"%{searchText.Trim()}%";
            query = query.Where(c =>
                EF.Functions.ILike(c.LegalName, pattern) ||
                EF.Functions.ILike(c.TradeName, pattern));
        }

        return await query
            .OrderBy(c => c.Id.Value)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Company>> ListActiveOrSuspendedAsync(CancellationToken ct = default)
        => await dbSet()
            .Where(c => c.Status == CompanyStatus.Active || c.Status == CompanyStatus.Suspended)
            .OrderBy(c => c.RegisteredAt)
            .ThenBy(c => c.LegalName)
            .ToListAsync(ct);

    private DbSet<Company> dbSet() => dbContext.Companies;
}
