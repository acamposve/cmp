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

    /// <summary>Existe al menos una suscripción Active/GracePeriod de la empresa
    /// (actividad comercial vigente, Doc 08 §5.1).</summary>
    Task<bool> HasActiveByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task AddAsync(Subscription subscription, CancellationToken ct = default);

    /// <summary>Suscripciones candidatas a renovación anticipada: vigentes cuya
    /// cobertura vence dentro de la ventana de 15 días (Doc 07 §3.2 paso 1).</summary>
    Task<IReadOnlyList<Subscription>> ListDueForRenewalAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Suscripciones con cobertura vencida y gracia aún no abierta
    /// (Doc 07 §3.2 paso 2).</summary>
    Task<IReadOnlyList<Subscription>> ListPendingGraceTransitionAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Suscripciones con la gracia vencida sin pago (Doc 07 §3.2 paso 3).</summary>
    Task<IReadOnlyList<Subscription>> ListGraceExpiredAsync(DateTimeOffset nowUtc, CancellationToken ct = default);
}
