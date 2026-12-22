using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Subscriptions.Domain;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Modules.Subscriptions.Application;

/// <summary>Mapeo agregado → DTO de respuesta (Doc 01 §4.5).</summary>
public static class SubscriptionResponseMapper
{
    public static SubscriptionResponse Map(this Subscription s) => new(
        s.Id.Value,
        s.CompanyId,
        s.ProductId,
        s.Cycle.ToString(),
        s.StartDate,
        s.CurrentPeriodEnd,
        s.UserQuotaLimit,
        s.ContractedModuleIds,
        s.ContractedCapabilityKeys,
        s.Status.ToString(),
        s.GracePeriodEndsAt,
        s.CancelledAt,
        s.CreatedAt);

    public static SubscriptionSummaryDto MapToSummary(this Subscription s) => new(
        s.Id.Value,
        s.CompanyId,
        s.ProductId,
        s.Cycle.ToString(),
        s.StartDate,
        s.CurrentPeriodEnd,
        s.UserQuotaLimit,
        s.ContractedModuleIds,
        s.ContractedCapabilityKeys,
        s.Status.ToString(),
        s.GracePeriodEndsAt);
}

public sealed class GetSubscriptionByIdQueryHandler(ISubscriptionRepository repository)
    : IQueryHandler<GetSubscriptionByIdQuery, SubscriptionResponse?>
{
    public async Task<Result<SubscriptionResponse?>> Handle(GetSubscriptionByIdQuery query, CancellationToken cancellationToken) =>
        Result.Success((await repository.GetByIdAsync(SubscriptionId.From(query.SubscriptionId), cancellationToken))?.Map());
}

public sealed class ListSubscriptionsQueryHandler(ISubscriptionRepository repository)
    : IQueryHandler<ListSubscriptionsQuery, IReadOnlyList<SubscriptionResponse>>
{
    public async Task<Result<IReadOnlyList<SubscriptionResponse>>> Handle(ListSubscriptionsQuery query, CancellationToken cancellationToken)
    {
        var list = query.CompanyId is { } companyId
            ? await repository.ListByCompanyAsync(companyId, cancellationToken)
            : await repository.ListAllAsync(cancellationToken);

        return Result.Success((IReadOnlyList<SubscriptionResponse>)list.Select(s => s.Map()).ToList());
    }
}

/// <summary>
/// Implementación del contrato público ISubscriptionsApi (Doc 07 §6.1). Alimenta el
/// puerto real IUserQuotaProvider de Identity (cupo, constitution §7.2) y el techo
/// del plan de Authorization (capacidades contratadas, Doc 05 §2.2).
/// </summary>
public sealed class SubscriptionsApi(ISubscriptionRepository repository) : ISubscriptionsApi
{
    public async Task<SubscriptionSummaryDto?> GetActiveByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        var subscription = await repository.GetActiveByCompanyAndProductAsync(companyId, productId, ct);
        return subscription is null ? null : subscription.MapToSummary();
    }

    public async Task<SubscriptionSummaryDto?> GetByIdAsync(
        Guid subscriptionId, CancellationToken ct = default)
    {
        if (subscriptionId == Guid.Empty)
        {
            return null;
        }

        var subscription = await repository.GetByIdAsync(SubscriptionId.From(subscriptionId), ct);
        return subscription is null ? null : subscription.MapToSummary();
    }

    public async Task<int> GetUserQuotaLimitAsync(Guid companyId, CancellationToken ct = default)
    {
        var subscriptions = await repository.ListByCompanyAsync(companyId, ct);
        var active = subscriptions.Where(s => s.Status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod).ToList();
        if (active.Count == 0)
        {
            return 0; // Sin suscripción activa: cupo cero (constitution §7.2).
        }

        return active.Max(s => s.UserQuotaLimit);
    }

    public async Task<IReadOnlySet<string>> GetContractedCapabilitiesAsync(Guid companyId, CancellationToken ct = default)
    {
        var subscriptions = await repository.ListByCompanyAsync(companyId, ct);
        var active = subscriptions.Where(s => s.Status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod);
        return (IReadOnlySet<string>)active
            .SelectMany(s => s.ContractedCapabilityKeys)
            .ToHashSet(StringComparer.Ordinal);
    }

    public async Task<bool> SuspendByCompanyAsync(Guid companyId, string reason, CancellationToken ct = default)
    {
        var subscriptions = await repository.ListByCompanyAsync(companyId, ct);
        var targets = subscriptions.Where(s => s.Status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod).ToList();
        foreach (var subscription in targets)
        {
            subscription.SuspendForDelinquency(reason, DateTimeOffset.UtcNow);
        }

        return targets.Count > 0;
    }

    public async Task<bool> ReactivateByCompanyAsync(Guid companyId, CancellationToken ct = default)
    {
        var suspended = await repository.ListSuspendedByCompanyAsync(companyId, ct);
        foreach (var subscription in suspended)
        {
            subscription.ReactivateFromDelinquency(DateTimeOffset.UtcNow);
        }

        return suspended.Count > 0;
    }

    public async Task<bool> HasActiveCommercialActivityAsync(Guid companyId, CancellationToken ct = default)
        => await repository.HasActiveByCompanyAsync(companyId, ct);

    public async Task<int> CountActiveAsync(CancellationToken ct = default)
    {
        // Contador global para el dashboard (Doc 15 §5.2): solo lectura.
        var all = await repository.ListAllAsync(ct);
        return all.Count(s => s.Status is SubscriptionStatus.Active or SubscriptionStatus.GracePeriod);
    }
}
