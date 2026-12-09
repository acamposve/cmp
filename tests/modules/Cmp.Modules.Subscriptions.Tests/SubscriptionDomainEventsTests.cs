using Cmp.Modules.Subscriptions.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Subscriptions.Tests;

/// <summary>
/// Cobertura de eventos de dominio de Subscription (trazabilidad, Doc 07 §5.3).
/// </summary>
public sealed class SubscriptionDomainEventsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    private static Subscription NewSubscription() =>
        Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);

    [Fact]
    public void U15SubscriptionDomainEventsExposeProperties()
    {
        var subscription = NewSubscription();
        var registered = subscription.DomainEvents.OfType<SubscriptionRegisteredDomainEvent>().Single();
        registered.SubscriptionId.ShouldBe(subscription.Id.Value);
        registered.CompanyId.ShouldBe(CompanyId);
        registered.OccurredAtUtc.ShouldBe(Now);
        registered.BillingCycle.ShouldBe("Monthly");

        subscription.RenewPeriod(Now.AddMonths(2), Now);
        var renewed = subscription.DomainEvents.OfType<SubscriptionRenewedDomainEvent>().Single();
        renewed.NewPeriodEnd.ShouldBe(Now.AddMonths(2));
        renewed.EventId.ShouldNotBe(Guid.Empty);
        renewed.CompanyId.ShouldBe(CompanyId);
        renewed.SubscriptionId.ShouldBe(subscription.Id.Value);
        renewed.ProductId.ShouldBe(ProductId);

        subscription.EnterGracePeriod(Now.AddDays(10), Now);
        var grace = subscription.DomainEvents.OfType<SubscriptionGracePeriodEnteredDomainEvent>().Single();
        grace.GracePeriodEndsAt.ShouldBe(Now.AddDays(10));
        grace.EventId.ShouldNotBe(Guid.Empty);
        grace.CompanyId.ShouldBe(CompanyId);
        grace.SubscriptionId.ShouldBe(subscription.Id.Value);
        grace.OccurredAtUtc.ShouldBe(Now);

        subscription.SuspendForDelinquency("mora", Now.AddHours(1));
        var suspended = subscription.DomainEvents.OfType<SubscriptionSuspendedForDelinquencyDomainEvent>().Single();
        suspended.Reason.ShouldBe("mora");
        suspended.EventId.ShouldNotBe(Guid.Empty);
        suspended.CompanyId.ShouldBe(CompanyId);
        suspended.SubscriptionId.ShouldBe(subscription.Id.Value);
        suspended.OccurredAtUtc.ShouldBe(Now.AddHours(1));

        subscription.ReactivateFromDelinquency(Now.AddHours(2));
        var reactivated = subscription.DomainEvents.OfType<SubscriptionReactivatedFromDelinquencyDomainEvent>().Single();
        reactivated.SubscriptionId.ShouldBe(subscription.Id.Value);
        reactivated.EventId.ShouldNotBe(Guid.Empty);
        reactivated.CompanyId.ShouldBe(CompanyId);
        reactivated.OccurredAtUtc.ShouldBe(Now.AddHours(2));

        subscription.Cancel("fin de contrato", Now.AddHours(3));
        var cancelled = subscription.DomainEvents.OfType<SubscriptionCancelledDomainEvent>().Single();
        cancelled.Reason.ShouldBe("fin de contrato");
        cancelled.EventId.ShouldNotBe(Guid.Empty);
        cancelled.CompanyId.ShouldBe(CompanyId);
        cancelled.SubscriptionId.ShouldBe(subscription.Id.Value);
        cancelled.OccurredAtUtc.ShouldBe(Now.AddHours(3));
    }

    [Fact]
    public void U16ScopeUpdatedEventCarriesNewScope()
    {
        var subscription = NewSubscription();

        subscription.UpdateContractedScope(50, [ModuleId], ["presencia-web.sitios.publicar"], Now);

        var updated = subscription.DomainEvents.OfType<SubscriptionScopeUpdatedDomainEvent>().Single();
        updated.UserQuotaLimit.ShouldBe(50);
        updated.OccurredAtUtc.ShouldBe(Now);
    }
}
