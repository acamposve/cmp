using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Licenses.Infrastructure;

/// <summary>Repositorio EF Core del agregado License (Doc 07 §2.2). RLS por company_id.</summary>
public sealed class LicenseRepository(LicensesDbContext dbContext) : ILicenseRepository
{
    public async Task<License?> GetByIdAsync(LicenseId id, CancellationToken ct = default)
        => await dbContext.Licenses.FirstOrDefaultAsync(l => l.Id == id, ct);

    public async Task<License?> GetActiveByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
        => await dbContext.Licenses.FirstOrDefaultAsync(l =>
            l.CompanyId == companyId && l.ProductId == productId && l.Status == LicenseStatus.Active, ct);

    public async Task<IReadOnlyList<License>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Licenses
            .Where(l => l.CompanyId == companyId)
            .OrderBy(l => l.IssuedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<License>> ListSuspendedByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Licenses
            .Where(l => l.CompanyId == companyId && l.Status == LicenseStatus.Suspended)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<License>> ListAllAsync(CancellationToken ct = default)
        => await dbContext.Licenses
            .OrderBy(l => l.IssuedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<License>> ListExpirableBySubscriptionAsync(
        Guid subscriptionId, CancellationToken ct = default)
        => await dbContext.Licenses
            .Where(l => l.SubscriptionId == subscriptionId
                && (l.Status == LicenseStatus.Active || l.Status == LicenseStatus.Suspended))
            .ToListAsync(ct);

    public async Task<bool> ExistsActiveByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
        => await dbContext.Licenses.AnyAsync(l =>
            l.CompanyId == companyId && l.ProductId == productId && l.Status == LicenseStatus.Active, ct);

    public async Task<bool> HasActiveByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Licenses.AnyAsync(l =>
            l.CompanyId == companyId && l.Status == LicenseStatus.Active, ct);

    public async Task AddAsync(License license, CancellationToken ct = default)
        => await dbContext.Licenses.AddAsync(license, ct);
}
