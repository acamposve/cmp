using Cmp.Modules.Subscriptions.Application;
using Cmp.Modules.Subscriptions.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Subscriptions.Infrastructure;

/// <summary>Repositorio EF Core del agregado Subscription (Doc 07 §2.1). RLS por company_id.</summary>
public sealed class SubscriptionRepository(SubscriptionsDbContext dbContext) : ISubscriptionRepository
{
    public async Task<Subscription?> GetByIdAsync(SubscriptionId id, CancellationToken ct = default)
        => await dbContext.Subscriptions.FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<Subscription?> GetActiveByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
        => await dbContext.Subscriptions.FirstOrDefaultAsync(s =>
            s.CompanyId == companyId
            && s.ProductId == productId
            && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.GracePeriod), ct);

    public async Task<IReadOnlyList<Subscription>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Subscriptions
            .Where(s => s.CompanyId == companyId)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Subscription>> ListAllAsync(CancellationToken ct = default)
        => await dbContext.Subscriptions
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Subscription>> ListSuspendedByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Subscriptions
            .Where(s => s.CompanyId == companyId && s.Status == SubscriptionStatus.Suspended)
            .ToListAsync(ct);

    public async Task<bool> ExistsActiveByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
        => await dbContext.Subscriptions.AnyAsync(s =>
            s.CompanyId == companyId
            && s.ProductId == productId
            && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.GracePeriod), ct);

    public async Task<bool> HasActiveByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Subscriptions.AnyAsync(s =>
            s.CompanyId == companyId
            && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.GracePeriod), ct);

    public async Task<IReadOnlyList<Subscription>> ListDueForRenewalAsync(
        DateTimeOffset nowUtc, CancellationToken ct = default)
        => await dbContext.Subscriptions
            .Where(s => (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.GracePeriod)
                && s.CurrentPeriodEnd <= nowUtc.AddDays(AnniversaryCalculator.RenewalLeadDays)
                && s.RenewalRequestedForPeriodEnd == null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Subscription>> ListPendingGraceTransitionAsync(
        DateTimeOffset nowUtc, CancellationToken ct = default)
        => await dbContext.Subscriptions
            .Where(s => s.Status == SubscriptionStatus.Active
                && s.CurrentPeriodEnd < nowUtc
                && s.GracePeriodEndsAt == null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Subscription>> ListGraceExpiredAsync(
        DateTimeOffset nowUtc, CancellationToken ct = default)
        => await dbContext.Subscriptions
            .Where(s => s.GracePeriodEndsAt != null
                && s.GracePeriodEndsAt < nowUtc
                && s.Status != SubscriptionStatus.Expired
                && s.Status != SubscriptionStatus.Cancelled)
            .ToListAsync(ct);

    public async Task AddAsync(Subscription subscription, CancellationToken ct = default)
        => await dbContext.Subscriptions.AddAsync(subscription, ct);
}
