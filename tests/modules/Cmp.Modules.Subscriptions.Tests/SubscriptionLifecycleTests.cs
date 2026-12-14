using Cmp.Modules.Subscriptions.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Subscriptions.Tests;

/// <summary>
/// Pruebas W3-T3 del ciclo de vida (Doc 07 §3, constitution §8.1–8.4):
/// AnniversaryCalculator (§3.3), ventana de renovación anticipada (§8.3),
/// corte por expiración sin extensión gratuita y solicitud de renovación
/// idempotente. Zona Horaria Comercial Oficial: America/Montevideo (§23.5).
/// </summary>
public class SubscriptionLifecycleTests
{
    private static readonly TimeZoneInfo CommercialTz =
        TimeZoneInfo.FindSystemTimeZoneById("America/Montevideo"); // UTC-3, sin DST.

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    private static Subscription NewSubscription(DateTimeOffset periodEnd) =>
        Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now.AddMonths(-1), currentPeriodEnd: periodEnd, userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);

    // ================================================================
    // AnniversaryCalculator (Doc 07 §3.3): aniversario 31 en abril vence el 30.
    // ================================================================
    [Fact]
    public void AnniversaryDay31InAprilExpiresOnDay30()
    {
        // Desde marzo (hora comercial): próximo vencimiento = 30/04 23:59:59.
        var from = new DateTimeOffset(2026, 3, 15, 0, 0, 0, TimeSpan.FromHours(-3));
        var next = AnniversaryCalculator.NextCoverageEnd(31, from, CommercialTz);

        var local = TimeZoneInfo.ConvertTime(next, CommercialTz);
        local.DateTime.ShouldBe(new DateTime(2026, 4, 30, 23, 59, 59));
    }

    // ================================================================
    // AnniversaryCalculator: día 31 en febrero vence el 28 (no bisiesto) y el
    // aniversario registrado nunca cambia.
    // ================================================================
    [Fact]
    public void AnniversaryDay31InFebruaryExpiresOnLastDay()
    {
        var from = new DateTimeOffset(2027, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var next = AnniversaryCalculator.NextCoverageEnd(31, from, CommercialTz);

        var local = TimeZoneInfo.ConvertTime(next, CommercialTz);
        local.Month.ShouldBe(2);
        local.Day.ShouldBe(28); // 2027 no es bisiesto.
    }

    [Fact]
    public void AnniversaryDay29InLeapFebruaryExpiresOn29()
    {
        // Desde enero 2028: próximo vencimiento = 29/02/2028 (bisiesto).
        var from = new DateTimeOffset(2028, 1, 20, 12, 0, 0, TimeSpan.Zero);
        var next = AnniversaryCalculator.NextCoverageEnd(29, from, CommercialTz);

        var local = TimeZoneInfo.ConvertTime(next, CommercialTz);
        local.Year.ShouldBe(2028);
        local.Month.ShouldBe(2);
        local.Day.ShouldBe(29); // 2028 bisiesto.
    }

    // ================================================================
    // Ventana de renovación: 15 días de antelación (constitution §8.3).
    // ================================================================
    [Fact]
    public void RenewalWindowOpensExactly15DaysBeforePeriodEnd()
    {
        var periodEnd = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.FromHours(-3));

        // 16 días antes: ventana cerrada.
        AnniversaryCalculator.IsRenewalWindowOpen(
            periodEnd, periodEnd.AddDays(-16), CommercialTz).ShouldBeFalse();

        // 15 días antes: ventana abierta (Doc 07 §3.2 paso 1).
        AnniversaryCalculator.IsRenewalWindowOpen(
            periodEnd, periodEnd.AddDays(-15), CommercialTz).ShouldBeTrue();

        // 1 día antes: abierta.
        AnniversaryCalculator.IsRenewalWindowOpen(
            periodEnd, periodEnd.AddDays(-1), CommercialTz).ShouldBeTrue();
    }

    // ================================================================
    // Solicitud de renovación: idempotente por período (Doc 07 §3.1).
    // ================================================================
    [Fact]
    public void RequestRenewalIsIdempotentPerPeriod()
    {
        var subscription = NewSubscription(Now.AddDays(10));

        subscription.RequestRenewal(Now);
        subscription.RequestRenewal(Now); // Re-ejecución del mismo día: sin efecto.

        subscription.RenewalRequestedForPeriodEnd.ShouldBe(Now.AddDays(10));
        subscription.DomainEvents.OfType<SubscriptionRenewalRequestedDomainEvent>()
            .Count().ShouldBe(1);
    }

    // ================================================================
    // Solicitud de renovación para suscripción cancelada → rechazada (Doc 07 §3.2 paso 1).
    // ================================================================
    [Fact]
    public void RequestRenewalForCancelledSubscriptionFails()
    {
        var subscription = NewSubscription(Now.AddDays(10));
        subscription.Cancel("motivo administrativo", Now);

        var act = () => subscription.RequestRenewal(Now);
        act.ShouldThrow<InvalidOperationException>();
    }

    // ================================================================
    // Corte por expiración: gracia vencida → Expired sin extender cobertura.
    // ================================================================
    [Fact]
    public void ExpireAfterGraceEndSetsExpiredWithoutExtendingCoverage()
    {
        var subscription = NewSubscription(Now.AddDays(-10));
        subscription.EnterGracePeriod(Now.AddDays(-1), Now.AddDays(-10));

        subscription.Expire(Now);

        subscription.Status.ShouldBe(SubscriptionStatus.Expired);
        subscription.GracePeriodEndsAt.ShouldBeNull();
        subscription.CurrentPeriodEnd.ShouldBe(Now.AddDays(-10)); // Sin extensión (§8.3).
        subscription.DomainEvents.OfType<SubscriptionExpiredDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // Expiración con cobertura pagada vigente → rechazada (§8.3: jamás se
    // recorta ni se extiende un período pagado).
    // ================================================================
    [Fact]
    public void ExpireWithActivePaidCoverageIsRejected()
    {
        var subscription = NewSubscription(Now.AddMonths(1));

        var act = () => subscription.Expire(Now);
        act.ShouldThrow<InvalidOperationException>()
            .Message.ShouldContain("cobertura pagada vigente");
    }

    // ================================================================
    // AnniversaryCalculator: validación de rango del día de aniversario.
    // ================================================================
    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public void AnniversaryCalculatorRejectsInvalidDays(int invalidDay)
    {
        var act = () => { AnniversaryCalculator.NextCoverageEnd(invalidDay, Now, CommercialTz); };
        Should.Throw<ArgumentOutOfRangeException>(act);
    }
}
