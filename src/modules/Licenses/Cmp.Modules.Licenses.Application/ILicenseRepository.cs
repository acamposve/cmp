using Cmp.Modules.Licenses.Domain;

namespace Cmp.Modules.Licenses.Application;

/// <summary>Repositorio del agregado License (Doc 01 §4.3). RLS por company_id.</summary>
public interface ILicenseRepository
{
    Task<License?> GetByIdAsync(LicenseId id, CancellationToken ct = default);

    /// <summary>Licencia activa de la empresa para el producto (constitution §8.2).</summary>
    Task<License?> GetActiveByCompanyAndProductAsync(Guid companyId, Guid productId, CancellationToken ct = default);

    Task<IReadOnlyList<License>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task<IReadOnlyList<License>> ListSuspendedByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task<IReadOnlyList<License>> ListAllAsync(CancellationToken ct = default);

    /// <summary>Licencias Active/Suspended de la suscripción indicada (corte por
    /// expiración, Doc 07 §3.2 paso 3).</summary>
    Task<IReadOnlyList<License>> ListExpirableBySubscriptionAsync(Guid subscriptionId, CancellationToken ct = default);

    Task<bool> ExistsActiveByCompanyAndProductAsync(Guid companyId, Guid productId, CancellationToken ct = default);

    /// <summary>Existe al menos una licencia Active de la empresa (actividad
    /// comercial vigente, Doc 08 §5.1).</summary>
    Task<bool> HasActiveByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task AddAsync(License license, CancellationToken ct = default);
}
