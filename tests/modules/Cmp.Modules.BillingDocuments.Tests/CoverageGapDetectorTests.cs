using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>
/// Pruebas unitarias del CoverageGapDetector (Doc 08 §4.2, constitution §9.4):
/// solapamientos, contigüidad [a,b), huecos parciales y la regla de que solo
/// las facturas Paid sustentan cobertura (Doc 08 §4.1).
/// </summary>
public sealed class CoverageGapDetectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    /// <summary>Crea un ítem de cobertura vía el factory interno del dominio.</summary>
    private static InvoiceItem NewItem(Guid subscriptionId, DateTimeOffset start, DateTimeOffset end)
    {
        var create = typeof(InvoiceItem).GetMethod("Create",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return (InvoiceItem)create!.Invoke(
            null, [InvoiceId.New(), CompanyId, subscriptionId, ModuleId, start, end])!;
    }

    /// <summary>Factura anulada con un único ítem en el intervalo dado.</summary>
    private static Invoice VoidedInvoiceWithItem(DateTimeOffset start, DateTimeOffset end)
    {
        var invoice = Invoice.Register(
            CompanyId, $"FAC-{Guid.CreateVersion7():N}", start, end,
            [new InvoiceItemData(SubscriptionId, ModuleId, start, end)], start);
        invoice.Void("prueba", Guid.CreateVersion7(), start);
        return invoice;
    }

    // G1: Sin otras coberturas → hueco completo del ítem anulado.
    [Fact]
    public void G1VoidedInvoiceWithoutOtherCoverageLeavesFullGap()
    {
        var voided = VoidedInvoiceWithItem(Now, Now.AddMonths(1));

        var gaps = CoverageGapDetector.DetectCoverageGaps(
            voided, [NewItem(SubscriptionId, Now.AddYears(1), Now.AddYears(2))], Now);

        gaps.ShouldHaveSingleItem();
        gaps[0].SubscriptionId.ShouldBe(SubscriptionId);
        gaps[0].Start.ShouldBe(Now);
        gaps[0].End.ShouldBe(Now.AddMonths(1));
    }

    // G2: Cobertura contigua [a,b) + [b,c) → sin hueco (Doc 08 §4.2).
    [Fact]
    public void G2ContiguousCoverageLeavesNoGap()
    {
        var voided = VoidedInvoiceWithItem(Now, Now.AddMonths(2));
        var paidItems = new[]
        {
            NewItem(SubscriptionId, Now, Now.AddMonths(1)),
            NewItem(SubscriptionId, Now.AddMonths(1), Now.AddMonths(2)),
        };

        CoverageGapDetector.DetectCoverageGaps(voided, paidItems, Now).ShouldBeEmpty();
    }

    // G3: Cobertura solapada total → sin hueco.
    [Fact]
    public void G3FullyOverlappingCoverageLeavesNoGap()
    {
        var voided = VoidedInvoiceWithItem(Now, Now.AddMonths(1));
        var paidItems = new[] { NewItem(SubscriptionId, Now.AddDays(-5), Now.AddMonths(2)) };

        CoverageGapDetector.DetectCoverageGaps(voided, paidItems, Now).ShouldBeEmpty();
    }

    // G4: Cobertura parcial → hueco en la parte no cubierta.
    [Fact]
    public void G4PartialCoverageLeavesPartialGap()
    {
        var voided = VoidedInvoiceWithItem(Now, Now.AddMonths(2));
        var paidItems = new[] { NewItem(SubscriptionId, Now, Now.AddMonths(1)) };

        var gap = CoverageGapDetector.DetectCoverageGaps(voided, paidItems, Now).ShouldHaveSingleItem();
        gap.Start.ShouldBe(Now.AddMonths(1));
        gap.End.ShouldBe(Now.AddMonths(2));
    }

    // G5: Dos coberturas con hueco intermedio → hueco exacto entre ambas
    //     (más el tramo final descubierto tras la segunda cobertura).
    [Fact]
    public void G5GapBetweenTwoCoveragesIsDetected()
    {
        var voided = VoidedInvoiceWithItem(Now, Now.AddMonths(3));
        var paidItems = new[]
        {
            NewItem(SubscriptionId, Now, Now.AddMonths(1)),
            NewItem(SubscriptionId, Now.AddMonths(1).AddDays(10), Now.AddMonths(2)),
        };

        var gaps = CoverageGapDetector.DetectCoverageGaps(voided, paidItems, Now);

        gaps.Count.ShouldBe(2);
        gaps[0].Start.ShouldBe(Now.AddMonths(1));
        gaps[0].End.ShouldBe(Now.AddMonths(1).AddDays(10));
        gaps[1].Start.ShouldBe(Now.AddMonths(2));
        gaps[1].End.ShouldBe(Now.AddMonths(3));
    }

    // G6: Hueco íntegramente en el pasado → no se reporta (§9.4).
    [Fact]
    public void G6PastOnlyGapIsNotReported()
    {
        var voided = VoidedInvoiceWithItem(Now.AddMonths(-3), Now.AddMonths(-1));

        CoverageGapDetector.DetectCoverageGaps(voided, [], Now).ShouldBeEmpty();
    }

    // G7: Hueco parcialmente pasado → se reporta el intervalo completo descubierto
    //     (el consumidor decide el recorte operativo; §9.4).
    [Fact]
    public void G7PartiallyFutureGapIsReportedFromItsStart()
    {
        var voided = VoidedInvoiceWithItem(Now.AddMonths(-1), Now.AddMonths(1));

        var gap = CoverageGapDetector.DetectCoverageGaps(voided, [], Now).ShouldHaveSingleItem();
        gap.Start.ShouldBe(Now.AddMonths(-1));
        gap.End.ShouldBe(Now.AddMonths(1));
    }

    // G8: Cobertura de OTRA suscripción no cubre el hueco (aislamiento por suscripción).
    [Fact]
    public void G8OtherSubscriptionCoverageDoesNotFillGap()
    {
        var otherSubscription = Guid.CreateVersion7();
        var voided = VoidedInvoiceWithItem(Now, Now.AddMonths(1));
        var paidItems = new[] { NewItem(otherSubscription, Now, Now.AddMonths(2)) };

        CoverageGapDetector.DetectCoverageGaps(voided, paidItems, Now).ShouldHaveSingleItem();
    }

    // G9: Resta de intervalos — contigüidad exacta no deja hueco.
    [Fact]
    public void G9SubtractHandlesContiguityAndOverlap()
    {
        var jan1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var jan15 = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var feb1 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var mar1 = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

        var result = CoverageGapDetector.Subtract(jan1, mar1, [(jan1, jan15), (jan15, feb1), (feb1, mar1)]);

        result.ShouldBeEmpty();
    }

    // G10: Resta de intervalos — hueco intermedio.
    [Fact]
    public void G10SubtractDetectsIntermediateGap()
    {
        var jan1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var jan10 = new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero);
        var feb1 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var feb10 = new DateTimeOffset(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);
        var mar1 = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

        var result = CoverageGapDetector.Subtract(jan1, mar1, [(jan1, jan10), (feb1, feb10)]);

        result.Count.ShouldBe(2);
        result[0].Start.ShouldBe(jan10);
        result[0].End.ShouldBe(feb1);
        result[1].Start.ShouldBe(feb10);
        result[1].End.ShouldBe(mar1);
    }
}
