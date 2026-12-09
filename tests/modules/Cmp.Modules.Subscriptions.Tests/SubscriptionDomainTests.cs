using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Subscriptions.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Subscriptions.Tests;

/// <summary>
/// Pruebas unitarias del agregado Subscription (Doc 07 §5.3, constitution §8):
/// ciclo de vida, renovaciones, gracia, mora y el invariante crítico de que el
/// vencimiento del período jamás suspende automáticamente (Doc 07 §2.2).
/// </summary>
public sealed class SubscriptionDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    private static Subscription NewSubscription(BillingCycle cycle = BillingCycle.Monthly) =>
        Subscription.Register(
            CompanyId, ProductId, cycle,
            startDate: Now,
            currentPeriodEnd: Now.AddMonths(1),
            userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);

    // ================================================================
    // U1: Register válida → Active, período correcto, evento SubscriptionRegistered.
    // ================================================================
    [Fact]
    public void U1RegisterWithValidDataCreatesActiveSubscription()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.UserQuotaLimit.ShouldBe(25);
        subscription.CurrentPeriodEnd.ShouldBe(Now.AddMonths(1));
        subscription.GracePeriodEndsAt.ShouldBeNull();
        subscription.DomainEvents.OfType<SubscriptionRegisteredDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U2: Register con período inválido (fin <= inicio) → error de validación.
    // ================================================================
    [Fact]
    public void U2RegisterWithInvalidPeriodFails()
    {
        var act = () => Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now, userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);

        Should.Throw<ArgumentException>(act);
    }

    // ================================================================
    // U3: Register con cupo no positivo → error (constitution §7.2).
    // ================================================================
    [Fact]
    public void U3RegisterWithNonPositiveQuotaFails()
    {
        var act = () => Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 0,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);

        Should.Throw<ArgumentException>(act);
    }

    // ================================================================
    // U4: RenewPeriod extiende el período y emite SubscriptionRenewed.
    // ================================================================
    [Fact]
    public void U4RenewPeriodExtendsPeriodAndEmitsEvent()
    {
        var subscription = NewSubscription();
        var newEnd = subscription.CurrentPeriodEnd.AddMonths(1);

        subscription.RenewPeriod(newEnd, Now);

        subscription.CurrentPeriodEnd.ShouldBe(newEnd);
        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.OfType<SubscriptionRenewedDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U5 (invariante crítico, Doc 07 §2.2): el vencimiento del período NO
    // suspende la suscripción ni revoca licencias — no existe método de
    // auto-suspensión por vencimiento y RenewPeriod exige fin > actual.
    // ================================================================
    [Fact]
    public void U5PeriodExpiryNeverSuspendsSubscription()
    {
        var subscription = NewSubscription();

        // Simulación del paso del tiempo: el agregado no expone ninguna operación
        // de auto-suspensión por vencimiento; el estado permanece Active.
        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.DomainEvents.OfType<SubscriptionSuspendedForDelinquencyDomainEvent>().ShouldBeEmpty();

        // La única vía de suspensión es la mora confirmada (SuspendForDelinquency).
        typeof(Subscription).GetMethods()
            .Where(m => m.Name.Contains("Suspend", StringComparison.Ordinal))
            .Select(m => m.Name)
            .ShouldBe(new[] { nameof(Subscription.SuspendForDelinquency) });
    }

    // ================================================================
    // U6: EnterGracePeriod desde Active → GracePeriod con fecha límite.
    // ================================================================
    [Fact]
    public void U6EnterGracePeriodFromActiveSetsGracePeriod()
    {
        var subscription = NewSubscription();

        subscription.EnterGracePeriod(Now.AddDays(10), Now);

        subscription.Status.ShouldBe(SubscriptionStatus.GracePeriod);
        subscription.GracePeriodEndsAt.ShouldBe(Now.AddDays(10));
        subscription.DomainEvents.OfType<SubscriptionGracePeriodEnteredDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U7: SuspendForDelinquency desde Active → Suspended (constitution §10.2).
    // ================================================================
    [Fact]
    public void U7SuspendForDelinquencySuspendsActiveSubscription()
    {
        var subscription = NewSubscription();

        subscription.SuspendForDelinquency("Dos facturas vencidas", Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
        subscription.DomainEvents.OfType<SubscriptionSuspendedForDelinquencyDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U8: SuspendForDelinquency sin motivo → error.
    // ================================================================
    [Fact]
    public void U8SuspendForDelinquencyWithoutReasonFails()
    {
        var subscription = NewSubscription();

        var act = () => subscription.SuspendForDelinquency("  ", Now);

        Should.Throw<ArgumentException>(act);
    }

    // ================================================================
    // U9: ReactivateFromDelinquency → Active y limpia la gracia.
    // ================================================================
    [Fact]
    public void U9ReactivateFromDelinquencyRestoresActive()
    {
        var subscription = NewSubscription();
        subscription.SuspendForDelinquency("mora", Now);

        subscription.ReactivateFromDelinquency(Now.AddHours(1));

        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        subscription.GracePeriodEndsAt.ShouldBeNull();
        subscription.DomainEvents.OfType<SubscriptionReactivatedFromDelinquencyDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U10: Cancel con motivo → Cancelled, irreversible (constitution §8.4).
    // ================================================================
    [Fact]
    public void U10CancelWithReasonMarksCancelledIrreversibly()
    {
        var subscription = NewSubscription();

        subscription.Cancel("fin de contrato", Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Cancelled);
        subscription.CancelledAt.ShouldNotBeNull();
        subscription.DomainEvents.OfType<SubscriptionCancelledDomainEvent>().ShouldNotBeEmpty();

        // Irreversible: ninguna operación de vida vuelve a Active.
        Should.Throw<InvalidOperationException>(() => subscription.RenewPeriod(Now.AddYears(1), Now));
        Should.Throw<InvalidOperationException>(() => subscription.SuspendForDelinquency("x", Now));
    }

    // ================================================================
    // U11: UpdateContractedScope valida cupo positivo y emite evento.
    // ================================================================
    [Fact]
    public void U11UpdateContractedScopeValidatesQuotaAndEmitsEvent()
    {
        var subscription = NewSubscription();

        Should.Throw<ArgumentException>(() =>
            subscription.UpdateContractedScope(0, [], [], Now));

        subscription.UpdateContractedScope(50, [ModuleId], ["presencia-web.sitios.publicar"], Now);
        subscription.UserQuotaLimit.ShouldBe(50);
        subscription.DomainEvents.OfType<SubscriptionScopeUpdatedDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U12: RenewPeriod con fecha pasada → error (no se extiende el pasado).
    // ================================================================
    [Fact]
    public void U12RenewPeriodWithPastDateFails()
    {
        var subscription = NewSubscription();

        var act = () => subscription.RenewPeriod(subscription.CurrentPeriodEnd.AddDays(-1), Now);

        Should.Throw<ArgumentException>(act);
    }

    // ================================================================
    // U13: EnterGracePeriod desde Suspended → error (solo desde Active).
    // ================================================================
    [Fact]
    public void U13EnterGracePeriodFromSuspendedFails()
    {
        var subscription = NewSubscription();
        subscription.SuspendForDelinquency("mora", Now);

        var act = () => subscription.EnterGracePeriod(Now.AddDays(5), Now);

        Should.Throw<InvalidOperationException>(act);
    }

    // ================================================================
    // U14: Cancel desde Suspended → permitido (cierre administrativo).
    // ================================================================
    [Fact]
    public void U14CancelFromSuspendedIsAllowed()
    {
        var subscription = NewSubscription();
        subscription.SuspendForDelinquency("mora", Now);

        subscription.Cancel("cierre administrativo", Now.AddHours(2));

        subscription.Status.ShouldBe(SubscriptionStatus.Cancelled);
    }
}
