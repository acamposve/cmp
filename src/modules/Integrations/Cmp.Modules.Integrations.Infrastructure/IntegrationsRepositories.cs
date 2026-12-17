using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>Repositorio EF de credenciales M2M (Doc 09 §2.1). Tabla global sin RLS.</summary>
public sealed class M2mCredentialRepository(IntegrationsDbContext dbContext) : IM2mCredentialRepository
{
    public async Task<M2mCredential?> GetByIdAsync(CredentialId id, CancellationToken ct = default) =>
        await dbContext.M2mCredentials.FindAsync([id], ct);

    public async Task<M2mCredential?> GetByClientIdAsync(string clientId, CancellationToken ct = default) =>
        await dbContext.M2mCredentials.FirstOrDefaultAsync(c => c.ClientId == clientId, ct);

    public async Task<IReadOnlyList<M2mCredential>> ListAsync(CancellationToken ct = default) =>
        await dbContext.M2mCredentials.AsNoTracking().OrderBy(c => c.CreatedAtUtc).ToListAsync(ct);

    public async Task AddAsync(M2mCredential credential, CancellationToken ct = default) =>
        await dbContext.M2mCredentials.AddAsync(credential, ct);

    public async Task<IReadOnlyList<M2mCredential>> ListWithExpiredGraceAsync(
        DateTimeOffset now, CancellationToken ct = default) =>
        await dbContext.M2mCredentials
            .Where(c => c.GraceRotationEndsAt != null && c.GraceRotationEndsAt <= now)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<M2mCredential>> ListExpiredAsync(
        DateTimeOffset now, CancellationToken ct = default) =>
        await dbContext.M2mCredentials
            .Where(c => c.ExpiresAt != null && c.ExpiresAt <= now
                && (c.Status == M2mCredentialStatus.Active || c.Status == M2mCredentialStatus.Rotated))
            .ToListAsync(ct);
}

/// <summary>Repositorio EF del techo de capacidades por producto (Doc 09 §2.2).</summary>
public sealed class ProductCapabilityApprovalRepository(IntegrationsDbContext dbContext)
    : IProductCapabilityApprovalRepository
{
    public async Task<ProductCapabilityApproval?> GetByIdAsync(ProductCapabilityApprovalId id, CancellationToken ct = default) =>
        await dbContext.CapabilityApprovals.FindAsync([id], ct);

    public async Task<IReadOnlyList<ProductCapabilityApproval>> ListByProductAsync(
        Guid productId, CancellationToken ct = default) =>
        await dbContext.CapabilityApprovals
            .Where(a => a.ProductId == productId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProductCapabilityApproval>> ListAllAsync(CancellationToken ct = default) =>
        await dbContext.CapabilityApprovals.AsNoTracking().ToListAsync(ct);

    public async Task AddAsync(ProductCapabilityApproval approval, CancellationToken ct = default) =>
        await dbContext.CapabilityApprovals.AddAsync(approval, ct);
}
