using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>
/// Pruebas del job de evaluación comercial (Doc 08 §5.3, §6): transiciones de
/// umbral, idempotencia por evaluation_date + company_id, emisión de los cuatro
/// eventos de mora y restauración del contexto de tenant.
/// </summary>
public sealed class CommercialStatusEvaluationJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();

    private readonly ICompaniesApi _companies = Substitute.For<ICompaniesApi>();
    private readonly IInvoiceRepository _invoices = Substitute.For<IInvoiceRepository>();
    private readonly FakeCommercialStatusEvaluationRepository _evaluations = new();
    private readonly ISubscriptionsApi _subscriptions = Substitute.For<ISubscriptionsApi>();
    private readonly ILicensesApi _licenses = Substitute.For<ILicensesApi>();
    private readonly IOutboxWriter _outbox = Substitute.For<IOutboxWriter>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly TestTenantContextAccessor _tenantAccessor = new();
    private readonly List<IntegrationEventEnvelope> _events = [];
    private readonly List<Invoice> _invoiceList = [];
    private readonly List<CompanySummaryDto> _companyList = [];
    private CompanySummaryDto _company = new(CompanyId, "Empresa", "Empresa", "Active");

    public CommercialStatusEvaluationJobTests()
    {
        _companies.GetByIdAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(_ => _company);
        _companies.ListActiveOrSuspendedAsync(Arg.Any<CancellationToken>())
            .Returns(_ => _companyList);
        _invoices.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(_ => _invoiceList);
        _subscriptions.HasActiveCommercialActivityAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(true);
        _licenses.HasActiveCommercialActivityAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(false);
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        _outbox.When(o => o.EnqueueAsync(Arg.Any<IntegrationEventEnvelope>(), Arg.Any<CancellationToken>()))
            .Do(call => _events.Add(call.Arg<IntegrationEventEnvelope>()));
        _companyList.Add(_company);
    }

    private CommercialStatusEvaluationJob CreateJob()
        => new(
            _companies,
            _invoices,
            _evaluations,
            _subscriptions,
            _licenses,
            _outbox,
            _unitOfWork,
            _tenantAccessor,
            Options.Create(new CommercialStatusOptions()),
            new FixedTimeProvider(Now),
            Substitute.For<ILogger<CommercialStatusEvaluationJob>>());

    private Invoice AddInvoice(string externalRef, DateTimeOffset dueAt, bool paid = false)
    {
        var invoice = Invoice.Register(
            CompanyId, externalRef, dueAt.AddDays(-2), dueAt,
            [new InvoiceItemData(SubscriptionId, ModuleId, dueAt.AddDays(-2), dueAt.AddDays(28))],
            dueAt.AddDays(-2));
        if (paid)
        {
            invoice.MarkAsPaid(Now, ActorId);
        }

        _invoiceList.Add(invoice);
        return invoice;
    }

    private void ClearCapturedEvents() => _events.Clear();

    // U12 + U17: una vencida y una no vencida → EnMora; solo Triggered (sin umbral).
    [Fact]
    public async Task U12OneOverdueEmitsTriggeredWithoutThreshold()
    {
        AddInvoice("FAC-1", Now.AddDays(-1));
        AddInvoice("FAC-2", Now.AddDays(10));

        var summary = await CreateJob().RunHourlyAsync();

        var outcome = summary.Evaluations.ShouldHaveSingleItem();
        outcome.Result.Status.ShouldBe(CommercialStatus.EnMora);
        outcome.Result.OverdueUnpaidInvoices.ShouldBe(1);
        outcome.Result.PendingNotDueInvoices.ShouldBe(1);
        outcome.EmittedEventTypes.ShouldBe([CommercialStatusEventEnvelope.Triggered]);
        _events.ShouldHaveSingleItem().EventType.ShouldBe(CommercialStatusEventEnvelope.Triggered);
        _events[0].Priority.ShouldBe(EventPriority.Normal);
        _events[0].Payload.RootElement.GetProperty("evaluationDate").GetString().ShouldBe("2026-12-16");
        _events[0].Payload.RootElement.GetProperty("overdueUnpaidInvoices").GetInt32().ShouldBe(1);
    }

    // U13: dos vencidas → Triggered + ThresholdExceeded de alta prioridad.
    [Fact]
    public async Task U13TwoOverdueEmitThresholdHighPriority()
    {
        AddInvoice("FAC-3", Now.AddDays(-1));
        AddInvoice("FAC-4", Now.AddDays(-2));

        var outcome = (await CreateJob().RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();

        outcome.Result.OverdueUnpaidInvoices.ShouldBe(2);
        outcome.EmittedEventTypes.ShouldBe(
        [
            CommercialStatusEventEnvelope.Triggered,
            CommercialStatusEventEnvelope.ThresholdExceeded,
        ]);
        _events.Count.ShouldBe(2);
        _events.Single(e => e.EventType == CommercialStatusEventEnvelope.ThresholdExceeded)
            .Priority.ShouldBe(EventPriority.HighPriorityRevocation);
        _events.Single(e => e.EventType == CommercialStatusEventEnvelope.Triggered)
            .Priority.ShouldBe(EventPriority.Normal);
    }

    // U14: 0 vencidas, 1 no vencida → Pendiente (transición desde AlDia sin eventos).
    [Fact]
    public async Task U14PendingNotDueIsPending()
    {
        AddInvoice("FAC-5", Now.AddDays(10));

        var outcome = (await CreateJob().RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();

        outcome.Result.Status.ShouldBe(CommercialStatus.Pendiente);
        outcome.Result.PendingNotDueInvoices.ShouldBe(1);
        outcome.EmittedEventTypes.ShouldBeEmpty();
    }

    // U15/U16: la actividad comercial (suscripción o licencia) decide AlDia vs. SinActividad.
    [Fact]
    public async Task U15AndU16CommercialActivityDrivesAlDiaOrSinActividad()
    {
        var job = CreateJob();

        var first = (await job.RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();
        first.Result.Status.ShouldBe(CommercialStatus.AlDia);

        _subscriptions.HasActiveCommercialActivityAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(false);
        _licenses.HasActiveCommercialActivityAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(true);

        var second = (await job.RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();
        second.Result.Status.ShouldBe(CommercialStatus.AlDia);

        _licenses.HasActiveCommercialActivityAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(false);

        var third = (await job.RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();
        third.Result.Status.ShouldBe(CommercialStatus.SinActividad);
    }

    // I12: re-ejecutar con el mismo estado no duplica eventos ni fotografías.
    [Fact]
    public async Task I12ReEvaluationIsIdempotent()
    {
        AddInvoice("FAC-6", Now.AddDays(-1));
        AddInvoice("FAC-7", Now.AddDays(-2));
        var job = CreateJob();

        await job.RunHourlyAsync();
        _events.Count.ShouldBe(2);
        ClearCapturedEvents();

        var second = (await job.RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();

        second.EmittedEventTypes.ShouldBeEmpty();
        _events.ShouldBeEmpty();
        _evaluations.Evaluations.ShouldHaveSingleItem();
    }

    // I8: pago que reduce de 2 a 1 vencidas → Regularized + Resolved, sin extender cobertura.
    [Fact]
    public async Task I8RegularizationFromTwoToOneEmitsRegularizedAndResolved()
    {
        var first = AddInvoice("FAC-8", Now.AddDays(-1));
        AddInvoice("FAC-9", Now.AddDays(-2));
        var job = CreateJob();

        await job.RunHourlyAsync();
        ClearCapturedEvents();
        first.MarkAsPaid(Now, ActorId);

        var outcome = (await job.RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();

        outcome.Result.Status.ShouldBe(CommercialStatus.EnMora);
        outcome.Result.OverdueUnpaidInvoices.ShouldBe(1);
        outcome.EmittedEventTypes.ShouldContain(CommercialStatusEventEnvelope.Regularized);
        outcome.EmittedEventTypes.ShouldContain(CommercialStatusEventEnvelope.Resolved);
        _events.Single(e => e.EventType == CommercialStatusEventEnvelope.Regularized)
            .Payload.RootElement.GetProperty("overdueUnpaidInvoices").GetInt32().ShouldBe(1);
        _evaluations.Evaluations.ShouldHaveSingleItem().ThresholdExceeded.ShouldBeFalse();
    }

    // Salir de EnMora sin haber superado el umbral emite solo Resolved.
    [Fact]
    public async Task LeavingMoraWithoutThresholdEmitsOnlyResolved()
    {
        var invoice = AddInvoice("FAC-10", Now.AddDays(-1));
        var job = CreateJob();
        await job.RunHourlyAsync();
        ClearCapturedEvents();
        invoice.MarkAsPaid(Now, ActorId);

        var outcome = (await job.RunHourlyAsync()).Evaluations.ShouldHaveSingleItem();

        outcome.EmittedEventTypes.ShouldBe([CommercialStatusEventEnvelope.Resolved]);
        _events.ShouldHaveSingleItem().EventType.ShouldBe(CommercialStatusEventEnvelope.Resolved);
    }

    [Fact]
    public async Task DeactivatedCompaniesAreNotEvaluated()
    {
        _company = new CompanySummaryDto(CompanyId, "Empresa", "Empresa", "Deactivated");
        _companyList.Clear();

        var result = await CreateJob().EvaluateCompanyAsync(CompanyId);

        result.ShouldBeNull();
        _evaluations.Evaluations.ShouldBeEmpty();
        _events.ShouldBeEmpty();
    }

    [Fact]
    public async Task EvaluateCompanyRestoresPreviousTenantContext()
    {
        var previous = new TenantContext(CompanyId, ActorId, null, false, Guid.CreateVersion7());
        _tenantAccessor.SetContext(previous);

        var outcome = await CreateJob().EvaluateCompanyAsync(CompanyId);

        outcome.ShouldNotBeNull();
        _tenantAccessor.Current.ShouldBe(previous);
    }

    [Fact]
    public async Task EvaluateCompanyIgnoresUnknownCompany()
    {
        _companies.GetByIdAsync(CompanyId, Arg.Any<CancellationToken>()).Returns((CompanySummaryDto?)null);

        var outcome = await CreateJob().EvaluateCompanyAsync(CompanyId);

        outcome.ShouldBeNull();
    }

    [Fact]
    public async Task InvoiceConsumerReevaluatesOnlyOnInvoiceEventsForACompany()
    {
        var consumer = new InvoiceCommercialStatusConsumer(CreateJob());

        await consumer.HandleAsync(Envelope("InvoicePaid", CompanyId));
        _evaluations.Evaluations.ShouldHaveSingleItem();

        await consumer.HandleAsync(Envelope("InvoiceRegistered", CompanyId));
        _evaluations.Evaluations.ShouldHaveSingleItem();

        await consumer.HandleAsync(Envelope("UserRoleChanged", CompanyId));
        await consumer.HandleAsync(Envelope("InvoiceVoided", null));
        _evaluations.Evaluations.ShouldHaveSingleItem();
    }

    private static IntegrationEventEnvelope Envelope(string eventType, Guid? companyId)
        => new(
            Guid.CreateVersion7(),
            eventType,
            Now,
            companyId,
            null,
            IntegrationEventEnvelope.CurrentSchemaVersion,
            null,
            EventPriority.Normal,
            JsonDocument.Parse("{}"));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestTenantContextAccessor : ITenantContextAccessor
    {
        public TenantContext Current { get; private set; } = TenantContext.Empty;

        public void SetContext(TenantContext tenantContext) => Current = tenantContext;

        public TenantContext Clear()
        {
            var previous = Current;
            Current = TenantContext.Empty;
            return previous;
        }
    }
}
