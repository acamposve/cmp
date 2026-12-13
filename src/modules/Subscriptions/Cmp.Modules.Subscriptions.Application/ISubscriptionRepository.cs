using Cmp.Modules.Subscriptions.Domain;

namespace Cmp.Modules.Subscriptions.Application;

/// <summary>Repositorio del agregado Subscription (Doc 01 §4.3). RLS por company_id.</summary>
public interface ISubscriptionRepository
{
    Task<Subscription?> GetByIdAsync(SubscriptionId id, CancellationToken ct = default);

    /// <summary>Suscripción activa o en gracia de la empresa para el producto
    /// (índice único parcial: una sola activa por empresa y producto).</summary>
    Task<Subscription?> GetActiveByCompanyAndProductAsync(Guid companyId, Guid productId, CancellationToken ct = default);

    Task<IReadOnlyList<Subscription>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Listado administrativo global (solo CMP Admin).</summary>
    Task<IReadOnlyList<Subscription>> ListAllAsync(CancellationToken ct = default);

    /// <summary>Suscripciones suspendidas por mora de la empresa (constitution §10.3).</summary>
    Task<IReadOnlyList<Subscription>> ListSuspendedByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task<bool> ExistsActiveByCompanyAndProductAsync(Guid companyId, Guid productId, CancellationToken ct = default);

    Task AddAsync(Subscription subscription, CancellationToken ct = default);
}
