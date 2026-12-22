namespace Cmp.Modules.Subscriptions.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Subscriptions (Doc 07 §6.1, Doc 01 §4.2).
/// Consumido por Identity (cupo de usuarios), Authorization (techo del plan),
/// Licenses y el host (adaptadores de puertos). Solo lectura.
/// </summary>
public interface ISubscriptionsApi
{
    /// <summary>Suscripción activa (o en gracia) de la empresa para el producto.</summary>
    Task<SubscriptionSummaryDto?> GetActiveByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default);

    /// <summary>Suscripción por Id (contrato de lectura; la RLS aplica según contexto).</summary>
    Task<SubscriptionSummaryDto?> GetByIdAsync(Guid subscriptionId, CancellationToken ct = default);

    /// <summary>Cupo global de usuarios contratado y vigente (constitution §7.2).
    /// Alimenta el puerto real IUserQuotaProvider de Identity (Doc 04 §5.1).</summary>
    Task<int> GetUserQuotaLimitAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Claves de capacidades contratadas por la empresa (techo del plan,
    /// Doc 05 §2.2). Alimenta IContractedCapabilitiesProvider de Authorization.</summary>
    Task<IReadOnlySet<string>> GetContractedCapabilitiesAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Suspende la suscripción por mora confirmada (constitution §10.2).</summary>
    Task<bool> SuspendByCompanyAsync(Guid companyId, string reason, CancellationToken ct = default);

    /// <summary>Reactiva las suscripciones suspendidas de la empresa (constitution §10.3).</summary>
    Task<bool> ReactivateByCompanyAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Indica si la empresa tiene al menos una suscripción Active o en
    /// GracePeriod (actividad comercial vigente, Doc 08 §5.1). Solo lectura.</summary>
    Task<bool> HasActiveCommercialActivityAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Contador global de suscripciones activas (Active o GracePeriod) para
    /// el dashboard (Doc 15 §5.2). Solo lectura, contadores enteros.</summary>
    Task<int> CountActiveAsync(CancellationToken ct = default);
}

/// <summary>Resumen de suscripción para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record SubscriptionSummaryDto(
    Guid Id,
    Guid CompanyId,
    Guid ProductId,
    string BillingCycle,
    DateTimeOffset StartDate,
    DateTimeOffset CurrentPeriodEnd,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys,
    string Status,
    DateTimeOffset? GracePeriodEndsAt);
