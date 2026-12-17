using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.Application;
using Cmp.Modules.Subscriptions.Domain;
using Cmp.Modules.Subscriptions.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Subscriptions.Tests;

/// <summary>
/// Pruebas unitarias de Application de Subscriptions (Doc 07 §5.3): validación
/// de capacidades aprobadas, unicidad, renovación y suspensión por mora.
/// </summary>
public sealed class SubscriptionsApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    private static (RegisterSubscriptionCommandHandler Handler, IProductsApi Products) CreateRegisterHandler(
        bool capabilitiesApproved = true)
    {
        var products = Substitute.For<IProductsApi>();
        products.GetProductByIdAsync(ProductId, Arg.Any<CancellationToken>())
            .Returns(new ProductSummaryDto(ProductId, "presencia-web", "Presencia Web", "Sitios web", true, "Active", Now));
        products.IsCapabilityApprovedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(capabilitiesApproved);

        var repository = Substitute.For<ISubscriptionRepository>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new RegisterSubscriptionCommandHandler(repository, products, audit, clock);
        return (handler, products);
    }

    // ================================================================
    // U1: registro con capacidades aprobadas → éxito.
    // ================================================================
    [Fact]
    public async Task U1RegisterWithApprovedCapabilitiesSucceeds()
    {
        var (handler, _) = CreateRegisterHandler(capabilitiesApproved: true);

        var result = await handler.Handle(
            new RegisterSubscriptionCommand(
                CompanyId, ProductId, "Monthly", 25, [ModuleId], ["presencia-web.sitios.publicar"]),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    // ================================================================
    // U2 (Doc 07 §5.3): capacidad no aprobada → rechazo (constitution §10.2).
    // ================================================================
    [Fact]
    public async Task U2RegisterWithUnapprovedCapabilityFails()
    {
        var (handler, _) = CreateRegisterHandler(capabilitiesApproved: false);

        var result = await handler.Handle(
            new RegisterSubscriptionCommand(
                CompanyId, ProductId, "Monthly", 25, [ModuleId],
                ["presencia-web.sitios.publicar"]),
            CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Code.ShouldBe("Subscriptions.Capability.NotApproved");
    }

    // ================================================================
    // U3: ciclo de facturación inválido → error de validación.
    // ================================================================
    [Fact]
    public async Task U3RegisterWithInvalidCycleFails()
    {
        var (handler, _) = CreateRegisterHandler(capabilitiesApproved: true);

        var result = await handler.Handle(
            new RegisterSubscriptionCommand(
                CompanyId, ProductId, "Semanal", 25, [], []),
            CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }

    // ================================================================
    // U4: RenewSubscriptionCommandHandler extiende el período.
    // ================================================================
    [Fact]
    public async Task U4RenewSubscriptionExtendsPeriod()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.GetByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new RenewSubscriptionCommandHandler(repository, audit, clock);
        var newEnd = Now.AddMonths(2);
        var result = await handler.Handle(new RenewSubscriptionCommand(subscription.Id.Value, newEnd), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.CurrentPeriodEnd.ShouldBe(newEnd);
    }

    // ================================================================
    // U5: CancelSubscriptionCommandHandler marca Cancelled.
    // ================================================================
    [Fact]
    public async Task U5CancelSubscriptionMarksCancelled()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.GetByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new CancelSubscriptionCommandHandler(repository, audit, clock);
        var result = await handler.Handle(
            new CancelSubscriptionCommand(subscription.Id.Value, "fin de contrato"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.Status.ShouldBe(SubscriptionStatus.Cancelled);
    }

    // ================================================================
    // U6: SuspendSubscriptionForDelinquencyCommandHandler suspende por mora.
    // ================================================================
    [Fact]
    public async Task U6SuspendForDelinquencySuspendsActiveSubscriptions()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Subscription> { subscription });
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new SuspendSubscriptionForDelinquencyCommandHandler(repository, audit, clock);
        var result = await handler.Handle(
            new SuspendSubscriptionForDelinquencyCommand(CompanyId, "dos facturas vencidas"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.Status.ShouldBe(SubscriptionStatus.Suspended);
    }

    // ================================================================
    // U7: ReactivateSubscriptionsCommandHandler reactiva las suspendidas.
    // ================================================================
    [Fact]
    public async Task U7ReactivateRestoresSuspendedSubscriptions()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);
        subscription.SuspendForDelinquency("mora", Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.ListSuspendedByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Subscription> { subscription });
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new ReactivateSubscriptionsCommandHandler(repository, audit, clock);
        var result = await handler.Handle(new ReactivateSubscriptionsCommand(CompanyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.Status.ShouldBe(SubscriptionStatus.Active);
    }

    // ================================================================
    // U8: GetUserQuotaLimitAsync devuelve el cupo máximo de suscripciones activas.
    // ================================================================
    [Fact]
    public async Task U8SubscriptionsApiReturnsMaxQuotaOfActiveSubscriptions()
    {
        var repository = Substitute.For<ISubscriptionRepository>();
        var s1 = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);
        repository.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Subscription> { s1 });

        var api = new SubscriptionsApi(repository);
        var quota = await api.GetUserQuotaLimitAsync(CompanyId, CancellationToken.None);

        quota.ShouldBe(25);
    }

    // U8b: actividad comercial vigente (Doc 08 §5.1) delega en el repositorio.
    [Fact]
    public async Task U8bSubscriptionsApiReportsActiveCommercialActivity()
    {
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.HasActiveByCompanyAsync(CompanyId, Arg.Any<CancellationToken>()).Returns(true);

        var api = new SubscriptionsApi(repository);

        (await api.HasActiveCommercialActivityAsync(CompanyId, CancellationToken.None)).ShouldBeTrue();
    }

    // ================================================================
    // U9: GetUserQuotaLimitAsync sin suscripciones → 0.
    // ================================================================
    [Fact]
    public async Task U9SubscriptionsApiWithoutSubscriptionsReturnsZero()
    {
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Subscription>());

        var api = new SubscriptionsApi(repository);
        var quota = await api.GetUserQuotaLimitAsync(CompanyId, CancellationToken.None);

        quota.ShouldBe(0);
    }

    // ================================================================
    // U10: UpdateSubscriptionScopeCommandHandler actualiza el alcance.
    // ================================================================
    [Fact]
    public async Task U10UpdateScopeUpdatesQuotaAndCapabilities()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.GetByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        var products = Substitute.For<IProductsApi>();
        products.IsCapabilityApprovedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new UpdateSubscriptionScopeCommandHandler(repository, products, audit, clock);
        var result = await handler.Handle(
            new UpdateSubscriptionScopeCommand(
                subscription.Id.Value, 50, [ModuleId], ["presencia-web.sitios.publicar"]),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subscription.UserQuotaLimit.ShouldBe(50);
    }

    // ================================================================
    // U11: GetSubscriptionByIdQueryHandler mapea la respuesta.
    // ================================================================
    [Fact]
    public async Task U11GetByIdQueryReturnsMappedResponse()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Annual,
            startDate: Now, currentPeriodEnd: Now.AddYears(1), userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.GetByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);

        var handler = new GetSubscriptionByIdQueryHandler(repository);
        var result = await handler.Handle(
            new GetSubscriptionByIdQuery(subscription.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldNotBeNull();
        result.Value.Id.ShouldBe(subscription.Id.Value);
        result.Value.Status.ShouldBe("Active");
        result.Value.BillingCycle.ShouldBe("Annual");
    }

    // ================================================================
    // U12: ListSubscriptionsQueryHandler lista por empresa.
    // ================================================================
    [Fact]
    public async Task U12ListQueryReturnsMappedResponses()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Subscription> { subscription });

        var handler = new ListSubscriptionsQueryHandler(repository);
        var result = await handler.Handle(new ListSubscriptionsQuery(CompanyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldHaveSingleItem();
        result.Value[0].UserQuotaLimit.ShouldBe(25);
    }

    // ================================================================
    // U13: SubscriptionsApi.GetActiveByCompanyAndProductAsync mapea el resumen.
    // ================================================================
    [Fact]
    public async Task U13SubscriptionsApiGetActiveByCompanyAndProductMapsSummary()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [ModuleId],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(subscription);

        var api = new SubscriptionsApi(repository);
        var summary = await api.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, CancellationToken.None);

        summary.ShouldNotBeNull();
        summary.Status.ShouldBe("Active");
        summary.ContractedCapabilityKeys.ShouldContain("presencia-web.sitios.publicar");
    }

    // U13b: GetByIdAsync mapea la suscripción y rechaza Guid.Empty.
    [Fact]
    public async Task U13bSubscriptionsApiGetByIdMapsSummaryAndHandlesEmpty()
    {
        var subscription = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [], contractedCapabilityKeys: [], occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.GetByIdAsync(Arg.Any<SubscriptionId>(), Arg.Any<CancellationToken>())
            .Returns(subscription);

        var api = new SubscriptionsApi(repository);
        var summary = await api.GetByIdAsync(subscription.Id.Value, CancellationToken.None);
        var missing = await api.GetByIdAsync(Guid.Empty, CancellationToken.None);

        summary.ShouldNotBeNull();
        summary.Id.ShouldBe(subscription.Id.Value);
        missing.ShouldBeNull();
    }

    // ================================================================
    // U14: GetContractedCapabilitiesAsync une las capacidades de las activas.
    // ================================================================
    [Fact]
    public async Task U14SubscriptionsApiUnionsContractedCapabilities()
    {
        var s1 = Subscription.Register(
            CompanyId, ProductId, BillingCycle.Monthly,
            startDate: Now, currentPeriodEnd: Now.AddMonths(1), userQuotaLimit: 25,
            contractedModuleIds: [],
            contractedCapabilityKeys: ["presencia-web.sitios.publicar"],
            occurredAtUtc: Now);
        var repository = Substitute.For<ISubscriptionRepository>();
        repository.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Subscription> { s1 });

        var api = new SubscriptionsApi(repository);
        var capabilities = await api.GetContractedCapabilitiesAsync(CompanyId, CancellationToken.None);

        capabilities.ShouldContain("presencia-web.sitios.publicar");
    }
}
