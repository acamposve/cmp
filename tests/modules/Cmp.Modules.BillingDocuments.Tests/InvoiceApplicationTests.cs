using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>
/// Pruebas unitarias de los handlers de BillingDocuments (Doc 08 §3-4, §7.3):
/// registro con unicidad de referencia externa, pago, anulación de Pending vs
/// Paid con/sin confirmación especial, reemplazo enlazado y el consumidor de
/// SubscriptionRenewalRequested (Doc 08 §8.3).
/// </summary>
public sealed class InvoiceApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();

    private readonly FakeInvoiceRepository _repository = new();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();
    private readonly IOutboxWriter _outbox = Substitute.For<IOutboxWriter>();
    private readonly IClock _clock = Substitute.For<IClock>();

    public InvoiceApplicationTests()
    {
        _clock.UtcNow.Returns(Now);
    }

    // A1: RegisterInvoiceCommand válido → Pending, persistido, auditado.
    [Fact]
    public async Task A1RegisterInvoiceSucceedsAndAudits()
    {
        var result = await new RegisterInvoiceCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(NewRegisterCommand("FAC-001"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        _repository.Invoices.ShouldHaveSingleItem();
        _repository.Invoices[0].Status.ShouldBe(InvoiceStatus.Pending);
        await _audit.Received(1).RecordAsync(Arg.Any<AuditEntryDraft>(), Arg.Any<CancellationToken>());
    }

    // A2: RegisterInvoiceCommand con referencia externa duplicada → 409 (I-7).
    [Fact]
    public async Task A2RegisterWithDuplicateExternalRefFails()
    {
        await new RegisterInvoiceCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(NewRegisterCommand("FAC-001"), CancellationToken.None);

        var result = await new RegisterInvoiceCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(NewRegisterCommand("FAC-001"), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe("BillingDocuments.ExternalRefDuplicate");
    }

    // A3: MarkAsPaid → Paid con fecha efectiva (constitution §9.3).
    [Fact]
    public async Task A3MarkAsPaidSucceeds()
    {
        var invoice = await RegisterInvoiceAsync("FAC-100");

        var result = await MarkPaidAsync(invoice.Id.Value);

        result.IsSuccess.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.PaidAt.ShouldBe(Now);
    }

    // A4: MarkAsPaid sobre factura ya pagada → 409 (I-7).
    [Fact]
    public async Task A4MarkAsPaidTwiceFails()
    {
        var invoice = await RegisterInvoiceAsync("FAC-101");
        await MarkPaidAsync(invoice.Id.Value);

        var result = await new MarkInvoiceAsPaidCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(new MarkInvoiceAsPaidCommand(invoice.Id.Value, Now.AddDays(1), ActorId), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe("BillingDocuments.AlreadyPaid");
    }

    // A5: Void de factura Pending sin confirmación especial → permitido.
    [Fact]
    public async Task A5VoidPendingInvoiceWithoutSpecialConfirmationSucceeds()
    {
        var invoice = await RegisterInvoiceAsync("FAC-200");

        var result = await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: false);

        result.IsSuccess.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Anulada);
    }

    // A6: Void de factura Paid SIN confirmación especial → 403 (I-4, constitution §9.4).
    [Fact]
    public async Task A6VoidPaidInvoiceWithoutSpecialConfirmationFails()
    {
        var invoice = await RegisterInvoiceAsync("FAC-201");
        await MarkPaidAsync(invoice.Id.Value);

        var result = await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: false);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Type.ShouldBe(ErrorType.Forbidden);
        result.Error!.Code.ShouldBe("BillingDocuments.SpecialConfirmationRequired");
        invoice.Status.ShouldBe(InvoiceStatus.Paid); // No se anuló.
    }

    // A7: Void de factura Paid CON confirmación especial → permitido (I-4).
    [Fact]
    public async Task A7VoidPaidInvoiceWithSpecialConfirmationSucceeds()
    {
        var invoice = await RegisterInvoiceAsync("FAC-202");
        await MarkPaidAsync(invoice.Id.Value);

        var result = await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: true);

        result.IsSuccess.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Anulada);
    }

    // A8: Void de factura Paid con hueco → evento de alta prioridad (Doc 08 §4.3).
    [Fact]
    public async Task A8VoidPaidInvoiceWithCoverageGapEmitsHighPriorityEvent()
    {
        var invoice = await RegisterInvoiceAsync("FAC-203");
        await MarkPaidAsync(invoice.Id.Value);

        var result = await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: true);

        result.IsSuccess.ShouldBeTrue();
        await _outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e =>
                e.EventType == "InvoiceVoidedCoverageGap"
                && e.Priority == EventPriority.HighPriorityRevocation),
            Arg.Any<CancellationToken>());
    }

    // A9: Void de factura Pending sin hueco → evento InvoiceVoided normal.
    [Fact]
    public async Task A9VoidPendingInvoiceWithoutGapEmitsNormalEvent()
    {
        var invoice = await RegisterInvoiceAsync("FAC-204");

        var result = await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: false);

        result.IsSuccess.ShouldBeTrue();
        await _outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e =>
                e.EventType == "InvoiceVoided"
                && e.Priority == EventPriority.Normal),
            Arg.Any<CancellationToken>());
    }

    // A10: Void de factura ya anulada → 409 (I-7).
    [Fact]
    public async Task A10VoidAlreadyVoidedInvoiceFails()
    {
        var invoice = await RegisterInvoiceAsync("FAC-204");
        await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: false);

        var result = await VoidInvoiceAsync(invoice.Id.Value, specialConfirmation: false);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe("BillingDocuments.AlreadyVoided");
    }

    // A11: Replace exige factura Anulada (constitution §9.4).
    [Fact]
    public async Task A11ReplaceNonVoidedInvoiceFails()
    {
        var invoice = await RegisterInvoiceAsync("FAC-300");

        var result = await new ReplaceInvoiceCommandHandler(_repository, _audit, _clock)
            .Handle(new ReplaceInvoiceCommand(
                invoice.Id.Value, "FAC-REPL", Now, Now.AddDays(30),
                [ItemData()], ActorId, "corrección"), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe("BillingDocuments.ReplaceRequiresVoided");
    }

    // A12: Replace de factura anulada → nueva factura + enlace 1:1.
    [Fact]
    public async Task A12ReplaceVoidedInvoiceCreatesLink()
    {
        var original = await RegisterInvoiceAsync("FAC-300");
        await VoidInvoiceAsync(original.Id.Value, specialConfirmation: false);

        var result = await new ReplaceInvoiceCommandHandler(_repository, _audit, _clock)
            .Handle(new ReplaceInvoiceCommand(
                original.Id.Value, "FAC-REPL", Now, Now.AddDays(30),
                [ItemData()], ActorId, "corrección de datos"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        var replacement = await _repository.GetByIdAsync(InvoiceId.From(result.Value));
        replacement.ShouldNotBeNull();
        replacement!.Status.ShouldBe(InvoiceStatus.Pending);
        var link = await _repository.GetReplacementByOriginalAsync(original.Id);
        link.ShouldNotBeNull();
        link!.ReplacementInvoiceId.Value.ShouldBe(replacement.Id.Value);
        link.Reason.ShouldBe("corrección de datos");
    }

    // A13: Replace doble → 409 (1:1, Doc 02 §3.5).
    [Fact]
    public async Task A13DoubleReplaceFails()
    {
        var original = await RegisterInvoiceAsync("FAC-301");
        await VoidInvoiceAsync(original.Id.Value, specialConfirmation: false);
        await new ReplaceInvoiceCommandHandler(_repository, _audit, _clock)
            .Handle(new ReplaceInvoiceCommand(
                original.Id.Value, "FAC-REPL-1", Now, Now.AddDays(30),
                [ItemData()], ActorId, "corrección"), CancellationToken.None);

        var result = await new ReplaceInvoiceCommandHandler(_repository, _audit, _clock)
            .Handle(new ReplaceInvoiceCommand(
                original.Id.Value, "FAC-REPL-2", Now, Now.AddDays(30),
                [ItemData()], ActorId, "otra corrección"), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe("BillingDocuments.AlreadyReplaced");
    }

    // A14: Consumidor de SubscriptionRenewalRequested → factura Pending con
    //      cobertura del período siguiente (Doc 08 §8.3, constitution §9.1).
    [Fact]
    public async Task A14RenewalRequestedGeneratesPendingRenewalInvoice()
    {
        var consumer = new SubscriptionRenewalRequestedConsumer(_repository, _audit, _clock);
        var periodEnd = Now.AddMonths(1);

        await consumer.HandleAsync(RenewalEnvelope(periodEnd), CancellationToken.None);

        var invoice = _repository.Invoices.ShouldHaveSingleItem();
        invoice.Status.ShouldBe(InvoiceStatus.Pending);
        invoice.ExternalDocumentRef.ShouldBe($"RENEWAL-{SubscriptionId}-{periodEnd:yyyyMMdd}");
        var item = invoice.Items.ShouldHaveSingleItem();
        item.CoverageStartAt.ShouldBe(periodEnd);
        item.CoverageEndAt.ShouldBe(periodEnd.AddMonths(1));
    }

    // A15: Consumidor idempotente (I-7): re-entrega no duplica la factura.
    [Fact]
    public async Task A15RenewalConsumerIsIdempotent()
    {
        var consumer = new SubscriptionRenewalRequestedConsumer(_repository, _audit, _clock);
        var envelope = RenewalEnvelope(Now.AddMonths(1));

        await consumer.HandleAsync(envelope, CancellationToken.None);
        await consumer.HandleAsync(envelope, CancellationToken.None);

        _repository.Invoices.ShouldHaveSingleItem();
    }

    // A16: Consumidor ignora otros tipos de evento.
    [Fact]
    public async Task A16ConsumerIgnoresOtherEventTypes()
    {
        var consumer = new SubscriptionRenewalRequestedConsumer(_repository, _audit, _clock);
        var envelope = new IntegrationEventEnvelope(
            Guid.CreateVersion7(), "LicenseActivated", Now, CompanyId, null,
            IntegrationEventEnvelope.CurrentSchemaVersion, null, EventPriority.Normal,
            JsonSerializer.SerializeToDocument(new { }));

        await consumer.HandleAsync(envelope, CancellationToken.None);

        _repository.Invoices.ShouldBeEmpty();
    }

    // A17: Consulta por Id devuelve la factura con sus ítems.
    [Fact]
    public async Task A17GetInvoiceByIdReturnsResponse()
    {
        var invoice = await RegisterInvoiceAsync("FAC-400");

        var result = await new GetInvoiceByIdQueryHandler(_repository)
            .Handle(new GetInvoiceByIdQuery(invoice.Id.Value), CancellationToken.None);

        result.Value.ShouldNotBeNull();
        result.Value!.ExternalDocumentRef.ShouldBe("FAC-400");
        result.Value.Items.ShouldHaveSingleItem();
        result.Value.Status.ShouldBe("Pending");
    }

    // A18: Consulta inexistente → null (404 en el endpoint).
    [Fact]
    public async Task A18GetInvoiceByIdReturnsNullWhenMissing()
    {
        var result = await new GetInvoiceByIdQueryHandler(_repository)
            .Handle(new GetInvoiceByIdQuery(Guid.CreateVersion7()), CancellationToken.None);

        result.Value.ShouldBeNull();
    }

    // A19: Listado por empresa y global.
    [Fact]
    public async Task A19ListInvoicesReturnsResponses()
    {
        await RegisterInvoiceAsync("FAC-400");
        await RegisterInvoiceAsync("FAC-401");

        var byCompany = await new ListInvoicesQueryHandler(_repository)
            .Handle(new ListInvoicesQuery(CompanyId), CancellationToken.None);
        var all = await new ListInvoicesQueryHandler(_repository)
            .Handle(new ListInvoicesQuery(null), CancellationToken.None);

        byCompany.Value.Count.ShouldBe(2);
        all.Value.Count.ShouldBe(2);
        byCompany.Value[0].Items.ShouldNotBeEmpty();
    }

    // ================================================================
    // Helpers.
    // ================================================================

    private static InvoiceItemData ItemData() => new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), Now, Now.AddMonths(1));

    private static RegisterInvoiceCommand NewRegisterCommand(string externalRef) => new(
        ActorId, CompanyId, externalRef, Now, Now.AddDays(30),
        [new InvoiceItemData(SubscriptionId, ModuleId, Now, Now.AddMonths(1))]);

    private async Task<Invoice> RegisterInvoiceAsync(string externalRef)
    {
        var result = await new RegisterInvoiceCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(NewRegisterCommand(externalRef), CancellationToken.None);
        result.IsSuccess.ShouldBeTrue();
        return (await _repository.GetByIdAsync(InvoiceId.From(result.Value)))!;
    }

    private async Task<Result> MarkPaidAsync(Guid invoiceId) =>
        await new MarkInvoiceAsPaidCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(new MarkInvoiceAsPaidCommand(invoiceId, Now, ActorId), CancellationToken.None);

    private async Task<Result> VoidInvoiceAsync(Guid invoiceId, bool specialConfirmation) =>
        await new VoidInvoiceCommandHandler(_repository, _outbox, _audit, _clock)
            .Handle(new VoidInvoiceCommand(invoiceId, "motivo de prueba", ActorId, specialConfirmation), CancellationToken.None);

    private static IntegrationEventEnvelope RenewalEnvelope(DateTimeOffset periodEnd) => new(
        Guid.CreateVersion7(),
        "SubscriptionRenewalRequested",
        Now,
        CompanyId,
        null,
        IntegrationEventEnvelope.CurrentSchemaVersion,
        null,
        EventPriority.Normal,
        JsonSerializer.SerializeToDocument(new
        {
            companyId = CompanyId,
            subscriptionId = SubscriptionId,
            productId = ModuleId,
            periodEnd,
        }));
}
