using Cmp.Modules.Integrations.Domain;

namespace Cmp.Modules.Integrations.Application;

/// <summary>Repositorio de credenciales M2M (Doc 09 §2.1). Tabla global sin RLS.</summary>
public interface IM2mCredentialRepository
{
    Task<M2mCredential?> GetByIdAsync(CredentialId id, CancellationToken ct = default);

    Task<M2mCredential?> GetByClientIdAsync(string clientId, CancellationToken ct = default);

    Task<IReadOnlyList<M2mCredential>> ListAsync(CancellationToken ct = default);

    Task AddAsync(M2mCredential credential, CancellationToken ct = default);

    /// <summary>Credenciales con ventana de gracia vencida (purga del sweeper, Doc 09 §3.3).</summary>
    Task<IReadOnlyList<M2mCredential>> ListWithExpiredGraceAsync(DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Credenciales Active con expires_at vencido (Doc 09 §3.3 regla 5).</summary>
    Task<IReadOnlyList<M2mCredential>> ListExpiredAsync(DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>Repositorio del techo de capacidades por producto (Doc 09 §2.2).</summary>
public interface IProductCapabilityApprovalRepository
{
    Task<ProductCapabilityApproval?> GetByIdAsync(ProductCapabilityApprovalId id, CancellationToken ct = default);

    Task<IReadOnlyList<ProductCapabilityApproval>> ListByProductAsync(Guid productId, CancellationToken ct = default);

    Task<IReadOnlyList<ProductCapabilityApproval>> ListAllAsync(CancellationToken ct = default);

    Task AddAsync(ProductCapabilityApproval approval, CancellationToken ct = default);
}
