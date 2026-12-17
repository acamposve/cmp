using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>
/// Pruebas del motor de estado comercial (Doc 08 §5, U12–U17): jerarquía
/// determinista, umbral de mora y día comercial en la Zona Horaria Comercial
/// Oficial con timestamps UTC.
/// </summary>
public sealed class CommercialStatusEngineTests
{
    private static readonly TimeZoneInfo CommercialTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("America/Montevideo");
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    private static Invoice PendingInvoice(string externalRef, DateTimeOffset dueAt)
        => Invoice.Register(
            CompanyId, externalRef, dueAt.AddDays(-2), dueAt,
            [new InvoiceItemData(SubscriptionId, ModuleId, dueAt.AddDays(-2), dueAt.AddDays(28))],
            dueAt.AddDays(-2));

    private static CommercialStatusResult Evaluate(
        bool hasActiveActivity, params Invoice[] invoices)
        => CommercialStatusEngine.Evaluate(hasActiveActivity, invoices, Now, CommercialTimeZone);

    // U12: 1 factura vencida e impaga → EnMora, sin suspensión (el umbral es 2).
    [Fact]
    public void U12OneOverdueInvoiceIsDelinquentWithoutThreshold()
    {
        var result = Evaluate(true, PendingInvoice("V-1", Now.AddDays(-1)));

        result.Status.ShouldBe(CommercialStatus.EnMora);
        result.OverdueUnpaidInvoices.ShouldBe(1);
        result.OverdueUnpaidInvoices.ShouldBeLessThan(2);
        result.PendingNotDueInvoices.ShouldBe(0);
    }

    // U13: 2 facturas vencidas e impagas → EnMora agravado (umbral 2).
    [Fact]
    public void U13TwoOverdueInvoicesExceedThreshold()
    {
        var result = Evaluate(
            true,
            PendingInvoice("V-2", Now.AddDays(-1)),
            PendingInvoice("V-3", Now.AddDays(-3)));

        result.Status.ShouldBe(CommercialStatus.EnMora);
        result.OverdueUnpaidInvoices.ShouldBe(2);
    }

    // U14: 0 vencidas y 1 Pending no vencida → Pendiente.
    [Fact]
    public void U14PendingNotDueInvoiceIsPending()
    {
        var result = Evaluate(true, PendingInvoice("V-4", Now.AddDays(5)));

        result.Status.ShouldBe(CommercialStatus.Pendiente);
        result.OverdueUnpaidInvoices.ShouldBe(0);
        result.PendingNotDueInvoices.ShouldBe(1);
    }

    // U15: 0 Pending y actividad activa → AlDia.
    [Fact]
    public void U15NoPendingWithActiveActivityIsUpToDate()
    {
        var result = Evaluate(true, PendingInvoice("V-5", Now.AddDays(5)));
        result.Status.ShouldBe(CommercialStatus.Pendiente);

        // Se paga la factura: desaparece la deuda y hay actividad vigente.
        result = Evaluate(true);
        result.Status.ShouldBe(CommercialStatus.AlDia);
        result.OverdueUnpaidInvoices.ShouldBe(0);
        result.PendingNotDueInvoices.ShouldBe(0);
    }

    // U16: 0 Pending y sin actividad comercial → SinActividad.
    [Fact]
    public void U16NoPendingWithoutActivityIsInactive()
    {
        var result = Evaluate(false);

        result.Status.ShouldBe(CommercialStatus.SinActividad);
    }

    // U17: vencida y además Pending no vencida → EnMora (prioridad máxima).
    [Fact]
    public void U17OverdueTakesPriorityOverPendingNotDue()
    {
        var result = Evaluate(
            true,
            PendingInvoice("V-6", Now.AddDays(-1)),
            PendingInvoice("V-7", Now.AddDays(10)));

        result.Status.ShouldBe(CommercialStatus.EnMora);
        result.OverdueUnpaidInvoices.ShouldBe(1);
        result.PendingNotDueInvoices.ShouldBe(1);
    }

    // Facturas Paid/Anulada no participan del cálculo de mora.
    [Fact]
    public void PaidAndVoidedInvoicesDoNotCountAsDebt()
    {
        var paid = PendingInvoice("V-8", Now.AddDays(-5));
        paid.MarkAsPaid(Now.AddDays(-2), Guid.CreateVersion7());

        var voided = PendingInvoice("V-9", Now.AddDays(-5));
        voided.Void("corrección", Guid.CreateVersion7(), Now.AddDays(-1));

        var result = Evaluate(true, paid, voided);

        result.Status.ShouldBe(CommercialStatus.AlDia);
        result.OverdueUnpaidInvoices.ShouldBe(0);
        result.PendingNotDueInvoices.ShouldBe(0);
    }

    // I-6: el día comercial se calcula en la Zona Horaria Comercial Oficial;
    // 02:00 UTC del 16/12 es 23:00 del 15/12 en America/Montevideo (UTC-3).
    [Fact]
    public void EvaluationDateUsesOfficialCommercialTimeZone()
    {
        var now = new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero);

        var result = CommercialStatusEngine.Evaluate(false, [], now, CommercialTimeZone);

        result.EvaluationDate.ShouldBe(new DateOnly(2026, 12, 15));
    }
}
