using System.Reflection;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.BillingDocuments.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>
/// Pruebas unitarias del agregado Invoice (Doc 08 §2-3, constitution §9):
/// registro, inmutabilidad, pago, anulación con/sin confirmación especial,
/// reemplazo enlazado e invariantes de cero datos monetarios (I-1).
/// </summary>
public sealed class InvoiceDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();

    // ================================================================
    // U1: Register válida → Pending, ítems de cobertura, evento InvoiceRegistered.
    // ================================================================
    [Fact]
    public void U1RegisterWithValidDataCreatesPendingInvoice()
    {
        var invoice = Invoice.Register(
            CompanyId, "FAC-001", Now, Now.AddDays(30), [Item()], Now);

        invoice.Status.ShouldBe(InvoiceStatus.Pending);
        invoice.PaidAt.ShouldBeNull();
        invoice.Items.ShouldHaveSingleItem();
        invoice.Items[0].CoverageStartAt.ShouldBe(Now);
        invoice.Items[0].CoverageEndAt.ShouldBe(Now.AddMonths(1));
        invoice.DomainEvents.OfType<InvoiceRegisteredDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U2: Register sin ítems → error (I-5).
    // ================================================================
    [Fact]
    public void U2RegisterWithoutItemsFails()
    {
        var act = () => Invoice.Register(
            CompanyId, "FAC-002", Now, Now.AddDays(30), [], Now);

        act.ShouldThrow<ArgumentException>().Message.ShouldContain("ítem");
    }

    // ================================================================
    // U3: Register con período de cobertura inválido → error (I-5).
    // ================================================================
    [Fact]
    public void U3RegisterWithInvalidCoveragePeriodFails()
    {
        var act = () => Invoice.Register(
            CompanyId, "FAC-003", Now, Now.AddDays(30),
            [Item(end: Now)], Now);

        act.ShouldThrow<ArgumentException>().Message.ShouldContain("cobertura");
    }

    // ================================================================
    // U4: Register con vencimiento anterior a la emisión → error.
    // ================================================================
    [Fact]
    public void U4RegisterWithDueBeforeIssuedFails()
    {
        var act = () => Invoice.Register(
            CompanyId, "FAC-004", Now, Now, [Item()], Now);

        act.ShouldThrow<ArgumentException>().Message.ShouldContain("vencimiento");
    }

    // ================================================================
    // U5: Register con referencia externa vacía → error.
    // ================================================================
    [Fact]
    public void U5RegisterWithEmptyExternalRefFails()
    {
        var act = () => Invoice.Register(
            CompanyId, "  ", Now, Now.AddDays(30), [Item()], Now);

        act.ShouldThrow<ArgumentException>().Message.ShouldContain("referencia");
    }

    // ================================================================
    // U6: MarkAsPaid → Paid con fecha efectiva y evento InvoicePaid (constitution §9.3).
    // ================================================================
    [Fact]
    public void U6MarkAsPaidSetsStatusAndEmitsEvent()
    {
        var invoice = NewPendingInvoice();

        invoice.MarkAsPaid(Now, ActorId);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.PaidAt.ShouldBe(Now);
        invoice.DomainEvents.OfType<InvoicePaidDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U7: MarkAsPaid idempotente (I-7): no re-emite InvoicePaid con otra fecha.
    // ================================================================
    [Fact]
    public void U7MarkAsPaidIsIdempotent()
    {
        var invoice = NewPaidInvoice();

        invoice.MarkAsPaid(Now.AddDays(5), ActorId);

        invoice.PaidAt.ShouldNotBeNull();
        invoice.PaidAt!.Value.ShouldBe(Now);
        invoice.DomainEvents.OfType<InvoicePaidDomainEvent>().Count().ShouldBe(1);
    }

    // ================================================================
    // U8: MarkAsPaid sobre factura Anulada → error (constitution §9.4).
    // ================================================================
    [Fact]
    public void U8MarkAsPaidOnVoidedInvoiceFails()
    {
        var invoice = NewPendingInvoice();
        invoice.Void("error de emisión", ActorId, Now);

        var act = () => invoice.MarkAsPaid(Now, ActorId);

        act.ShouldThrow<InvalidOperationException>().Message.ShouldContain("anulada");
    }

    // ================================================================
    // U9: Void con motivo → Anulada, conserva el original (I-2), evento InvoiceVoided.
    // ================================================================
    [Fact]
    public void U9VoidWithReasonMarksAnuladaAndPreservesData()
    {
        var invoice = NewPaidInvoice();
        var originalRef = invoice.ExternalDocumentRef;

        invoice.Void("corrección de datos", ActorId, Now);

        invoice.Status.ShouldBe(InvoiceStatus.Anulada);
        invoice.ExternalDocumentRef.ShouldBe(originalRef); // El original se conserva.
        invoice.PaidAt.ShouldBeNull(); // CHECK de Doc 02 §3.5: paid_at solo con status='Paid'.
        invoice.DomainEvents.OfType<InvoiceVoidedDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U10: Void sin motivo → error (constitution §9.4).
    // ================================================================
    [Fact]
    public void U10VoidWithoutReasonFails()
    {
        var invoice = NewPendingInvoice();

        var act = () => invoice.Void("", ActorId, Now);

        act.ShouldThrow<ArgumentException>().Message.ShouldContain("motivo");
    }

    // ================================================================
    // U11: Void idempotente sobre factura ya Anulada (I-7).
    // ================================================================
    [Fact]
    public void U11VoidIsIdempotent()
    {
        var invoice = NewPendingInvoice();
        invoice.Void("primera anulación", ActorId, Now);

        invoice.Void("segunda anulación", ActorId, Now.AddMinutes(1));

        invoice.DomainEvents.OfType<InvoiceVoidedDomainEvent>().Count().ShouldBe(1);
    }

    // ================================================================
    // U12: InvoiceReplacement.Link con motivo y actor obligatorios.
    // ================================================================
    [Fact]
    public void U12ReplacementLinkRequiresReasonAndActor()
    {
        var original = InvoiceId.New();
        var replacement = InvoiceId.New();

        var act1 = () => InvoiceReplacement.Link(original, replacement, " ", ActorId, Now);
        var act2 = () => InvoiceReplacement.Link(original, replacement, "motivo", Guid.Empty, Now);
        var act3 = () => InvoiceReplacement.Link(original, original, "motivo", ActorId, Now);

        act1.ShouldThrow<ArgumentException>().Message.ShouldContain("motivo");
        act2.ShouldThrow<ArgumentException>().Message.ShouldContain("actor");
        act3.ShouldThrow<ArgumentException>().Message.ShouldContain("sí misma");
    }

    // ================================================================
    // U13: Invariante I-1 — cero campos monetarios en el agregado.
    // ================================================================
    [Fact]
    public void U13InvoiceHasNoMonetaryProperties()
    {
        var forbidden = new[] { "Amount", "Price", "Currency", "Tax", "Balance", "PaymentMethod" };
        var invoiceType = typeof(Invoice);
        var itemType = typeof(InvoiceItem);

        foreach (var type in new[] { invoiceType, itemType })
        {
            foreach (var property in type.GetProperties())
            {
                forbidden.ShouldNotContain(property.Name,
                    $"I-1 (constitution §2.2): propiedad monetaria prohibida {type.Name}.{property.Name}");
            }
        }
    }

    // ================================================================
    // U14: InvoiceItem.Create valida empresa, suscripción y módulo obligatorios.
    // ================================================================
    [Fact]
    public void U14InvoiceItemValidatesRequiredReferences()
    {
        var invoiceId = InvoiceId.New();
        var create = typeof(InvoiceItem).GetMethod("Create",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        var act1 = () => create!.Invoke(null, [invoiceId, Guid.Empty, SubscriptionId, ModuleId, Now, Now.AddMonths(1)]);
        var act2 = () => create!.Invoke(null, [invoiceId, CompanyId, Guid.Empty, ModuleId, Now, Now.AddMonths(1)]);
        var act3 = () => create!.Invoke(null, [invoiceId, CompanyId, SubscriptionId, Guid.Empty, Now, Now.AddMonths(1)]);

        Should.Throw<TargetInvocationException>(act1).InnerException!.Message.ShouldContain("empresa");
        Should.Throw<TargetInvocationException>(act2).InnerException!.Message.ShouldContain("suscripción");
        Should.Throw<TargetInvocationException>(act3).InnerException!.Message.ShouldContain("módulo");
    }

    // ================================================================
    // U15: Ids UUID v7 — From rechaza Guid.Empty y New genera v7.
    // ================================================================
    [Fact]
    public void U15IdsRejectEmptyAndUseUuidV7()
    {
        Should.Throw<ArgumentException>(() => InvoiceId.From(Guid.Empty));
        Should.Throw<ArgumentException>(() => InvoiceItemId.From(Guid.Empty));
        Should.Throw<ArgumentException>(() => InvoiceReplacementId.From(Guid.Empty));

        InvoiceId.New().Value.ToString().ShouldNotBe(Guid.Empty.ToString());
        InvoiceItemId.New().Value.ShouldNotBe(Guid.Empty);
        InvoiceReplacementId.New().Value.ShouldNotBe(Guid.Empty);
    }

    // ================================================================
    // U16: ToString de los ids devuelve el Guid.
    // ================================================================
    [Fact]
    public void U16IdToStringReturnsValue()
    {
        var id = Guid.CreateVersion7();
        InvoiceId.From(id).ToString().ShouldBe(id.ToString());
        InvoiceItemId.From(id).ToString().ShouldBe(id.ToString());
        InvoiceReplacementId.From(id).ToString().ShouldBe(id.ToString());
    }

    private static InvoiceItemData Item(DateTimeOffset? start = null, DateTimeOffset? end = null) => new(
        SubscriptionId, ModuleId, start ?? Now, end ?? Now.AddMonths(1));

    private static Invoice NewPendingInvoice() =>
        Invoice.Register(CompanyId, "FAC-TEST", Now, Now.AddDays(30), [Item()], Now);

    private static Invoice NewPaidInvoice()
    {
        var invoice = NewPendingInvoice();
        invoice.MarkAsPaid(Now, ActorId);
        return invoice;
    }
}
