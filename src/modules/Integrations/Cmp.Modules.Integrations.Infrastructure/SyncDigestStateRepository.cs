using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>Repositorio EF del estado de epochs del Sync Digest (RLS por company_id).</summary>
public sealed class SyncDigestStateRepository(IntegrationsDbContext dbContext)
    : ISyncDigestStateRepository
{
    public async Task<SyncDigestState?> GetByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
        => await dbContext.SyncDigestStates
            .FirstOrDefaultAsync(s => s.CompanyId == companyId && s.ProductId == productId, ct);

    public async Task AddAsync(SyncDigestState state, CancellationToken ct = default)
        => await dbContext.SyncDigestStates.AddAsync(state, ct);
}
