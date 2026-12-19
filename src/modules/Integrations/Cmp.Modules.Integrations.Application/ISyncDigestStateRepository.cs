using Cmp.Modules.Integrations.Domain;

namespace Cmp.Modules.Integrations.Application;

/// <summary>Persistencia del estado de epochs por (empresa, producto) del Sync Digest.</summary>
public interface ISyncDigestStateRepository
{
    Task<SyncDigestState?> GetByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default);

    Task AddAsync(SyncDigestState state, CancellationToken ct = default);
}
