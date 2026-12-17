using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Licenses.Tests;

/// <summary>
/// Pruebas unitarias de Application de Licenses (Doc 07 §5.3): invariante de
/// seguridad del lease (403 si no Active), TTL máximo de 72 h y filtrado de
/// capacidades contratadas ∩ aprobadas.
/// </summary>
public sealed class LicensesApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();

    private static readonly IReadOnlySet<string> ApprovedCapabilities =
        new HashSet<string> { "presencia-web.sitios.publicar", "presencia-web.sitios.comentar" };

    private sealed class StubSigner : ILicenseLeaseSigner
    {
        public SignedLeaseRequest? LastRequest { get; private set; }

        public Task<SignedLicenseLeaseDto> SignAsync(SignedLeaseRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(new SignedLicenseLeaseDto(
                "lease-token", "test-kid", request.IssuedAtUtc, request.IssuedAtUtc.Add(SignedLeaseRequest.MaxTtl)));
        }
    }

    private static SubscriptionSummaryDto ActiveSubscription(
        IReadOnlyList<string>? contracted = null) => new(
        Guid.CreateVersion7(), CompanyId, ProductId, "Monthly",
        Now, Now.AddMonths(1), 25, [ProductId],
        contracted ?? ["presencia-web.sitios.publicar"], "Active", null);

    private static (IssueSignedLeaseCommandHandler Handler, StubSigner Signer) CreateHandler(
        SubscriptionSummaryDto? subscription,
        License? license = null)
    {
        var subs = Substitute.For<ISubscriptionsApi>();
        if (subscription is not null)
        {
            subs.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
                .Returns(subscription);
        }

        var products = Substitute.For<IProductsApi>();
        products.GetApprovedCapabilitiesAsync(ProductId, Arg.Any<CancellationToken>())
            .Returns(ApprovedCapabilities);

        var licenses = Substitute.For<ILicenseRepository>();
        if (subscription is not null)
        {
            licenses.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
                .Returns(license ?? License.Activate(CompanyId, subscription.Id, ProductId, Now));
        }

        var signer = new StubSigner();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new IssueSignedLeaseCommandHandler(licenses, subs, products, signer, audit, clock);
        return (handler, signer);
    }

    // ================================================================
    // U1: Lease con suscripción Active y licencia Active → token firmado
    // con TTL exacto de 72 h (constitution §11.7).
    // ================================================================
    [Fact]
    public async Task U1IssueLeaseWithActiveSubscriptionAndLicenseSucceedsWith72hTtl()
    {
        var subscription = ActiveSubscription();
        var (handler, signer) = CreateHandler(subscription);

        var result = await handler.Handle(new IssueSignedLeaseCommand(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ExpiresAt.ShouldBe(result.Value.IssuedAt.AddHours(72));
        signer.LastRequest.ShouldNotBeNull();
        signer.LastRequest.UserQuotaLimit.ShouldBe(25);
    }

    // ================================================================
    // U2 (invariante de seguridad, Doc 07 §4.3): suscripción no Active → 403.
    // ================================================================
    [Fact]
    public async Task U2IssueLeaseWithSuspendedSubscriptionIsForbidden()
    {
        var suspended = new SubscriptionSummaryDto(
            Guid.CreateVersion7(), CompanyId, ProductId, "Monthly",
            Now, Now.AddMonths(1), 25, [ProductId],
            ["presencia-web.sitios.publicar"], "Suspended", null);
        var (handler, _) = CreateHandler(suspended);

        var result = await handler.Handle(new IssueSignedLeaseCommand(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
    }

    // ================================================================
    // U3 (invariante de seguridad, Doc 07 §4.3): licencia suspendida → 403.
    // ================================================================
    [Fact]
    public async Task U3IssueLeaseWithSuspendedLicenseIsForbidden()
    {
        var subscription = ActiveSubscription();
        var suspendedLicense = License.Activate(CompanyId, subscription.Id, ProductId, Now);
        suspendedLicense.Suspend("mora", Now);
        var (handler, _) = CreateHandler(subscription, suspendedLicense);

        var result = await handler.Handle(new IssueSignedLeaseCommand(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
    }

    // ================================================================
    // U4: sin suscripción activa → rechazo (no se filtra la existencia:
    // mismo resultado Forbidden que el caso no-Active, Doc 07 §4.3).
    // ================================================================
    [Fact]
    public async Task U4IssueLeaseWithoutSubscriptionFails()
    {
        var (handler, _) = CreateHandler(subscription: null);

        var result = await handler.Handle(new IssueSignedLeaseCommand(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
    }

    // ================================================================
    // U5: TTL del lease nunca excede 72 h (SignedLeaseRequest.MaxTtl).
    // ================================================================
    [Fact]
    public void U5LeaseMaxTtlIs72Hours()
    {
        SignedLeaseRequest.MaxTtl.ShouldBe(TimeSpan.FromHours(72));
    }

    // ================================================================
    // U6: capacidades del lease = contratadas ∩ aprobadas (Doc 06 §4.3.1).
    // ================================================================
    [Fact]
    public async Task U6LeaseCapabilitiesAreIntersectionOfContractedAndApproved()
    {
        var contracted = new[] { "presencia-web.sitios.publicar", "presencia-web.chat.premium" };
        var (handler, signer) = CreateHandler(ActiveSubscription(contracted));

        var result = await handler.Handle(new IssueSignedLeaseCommand(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        signer.LastRequest!.ApprovedCapabilities.ShouldBe(["presencia-web.sitios.publicar"]);
    }

    // ================================================================
    // U7: SuspendLicenseCommandHandler encola LicenseSuspended con
    // HighPriorityRevocation (Push Revocation, constitution §11.8).
    // ================================================================
    [Fact]
    public async Task U7SuspendLicenseEnqueuesHighPriorityRevocationEvent()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.GetByIdAsync(license.Id, Arg.Any<CancellationToken>()).Returns(license);
        var outbox = Substitute.For<IOutboxWriter>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new SuspendLicenseCommandHandler(licenses, outbox, audit, clock);
        var result = await handler.Handle(new SuspendLicenseCommand(license.Id.Value, "mora"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e => e.Priority == EventPriority.HighPriorityRevocation),
            Arg.Any<CancellationToken>());
    }

    // ================================================================
    // U8: RevokeLicenseCommandHandler también encola alta prioridad.
    // ================================================================
    [Fact]
    public async Task U8RevokeLicenseEnqueuesHighPriorityRevocationEvent()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.GetByIdAsync(license.Id, Arg.Any<CancellationToken>()).Returns(license);
        var outbox = Substitute.For<IOutboxWriter>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new RevokeLicenseCommandHandler(licenses, outbox, audit, clock);
        var result = await handler.Handle(new RevokeLicenseCommand(license.Id.Value, "fraude"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e => e.Priority == EventPriority.HighPriorityRevocation),
            Arg.Any<CancellationToken>());
    }

    // ================================================================
    // U9: IssueLicense exige suscripción activa (constitution §8.2).
    // ================================================================
    [Fact]
    public async Task U9IssueLicenseRequiresActiveSubscription()
    {
        var subs = Substitute.For<ISubscriptionsApi>();
        subs.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns((SubscriptionSummaryDto?)null);
        var licenses = Substitute.For<ILicenseRepository>();
        var audit = Substitute.For<IAuditRecorder>();
        var outbox = Substitute.For<IOutboxWriter>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new IssueLicenseCommandHandler(licenses, subs, outbox, audit, clock);
        var result = await handler.Handle(
            new IssueLicenseCommand(CompanyId, Guid.CreateVersion7(), ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
    }

    // ================================================================
    // U10: el lease lleva el cupo de usuarios de la suscripción (Doc 07 §4.2).
    // ================================================================
    [Fact]
    public async Task U10LeaseCarriesSubscriptionQuotaAndIds()
    {
        var subscription = ActiveSubscription();
        var (handler, signer) = CreateHandler(subscription);

        var result = await handler.Handle(new IssueSignedLeaseCommand(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        signer.LastRequest.ShouldNotBeNull();
        signer.LastRequest.SubscriptionId.ShouldBe(subscription.Id);
        signer.LastRequest.UserQuotaLimit.ShouldBe(25);
    }

    // ================================================================
    // U11: GetLicenseByIdQueryHandler mapea la respuesta.
    // ================================================================
    [Fact]
    public async Task U11GetLicenseByIdQueryMapsResponse()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.GetByIdAsync(license.Id, Arg.Any<CancellationToken>()).Returns(license);

        var handler = new GetLicenseByIdQueryHandler(licenses);
        var result = await handler.Handle(new GetLicenseByIdQuery(license.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldNotBeNull();
        result.Value.Id.ShouldBe(license.Id.Value);
        result.Value.Status.ShouldBe("Active");
    }

    // ================================================================
    // U12: ListLicensesQueryHandler lista por empresa.
    // ================================================================
    [Fact]
    public async Task U12ListLicensesQueryReturnsMappedResponses()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Domain.License> { license });

        var handler = new ListLicensesQueryHandler(licenses);
        var result = await handler.Handle(new ListLicensesQuery(CompanyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldHaveSingleItem();
        result.Value[0].Status.ShouldBe("Active");
    }

    // ================================================================
    // U13: SuspendLicensesByCompanyCommandHandler suspende todas las activas.
    // ================================================================
    [Fact]
    public async Task U13SuspendByCompanySuspendsAllActiveLicenses()
    {
        var l1 = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var l2 = License.Activate(CompanyId, Guid.CreateVersion7(), ProductId, Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Domain.License> { l1, l2 });
        var outbox = Substitute.For<IOutboxWriter>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new SuspendLicensesByCompanyCommandHandler(licenses, outbox, audit, clock);
        var result = await handler.Handle(
            new SuspendLicensesByCompanyCommand(CompanyId, "mora"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        l1.Status.ShouldBe(LicenseStatus.Suspended);
        l2.Status.ShouldBe(LicenseStatus.Suspended);
    }

    // ================================================================
    // U14: ReactivateLicensesByCompanyCommandHandler reactiva las suspendidas.
    // ================================================================
    [Fact]
    public async Task U14ReactivateByCompanyRestoresSuspendedLicenses()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Suspend("mora", Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ListSuspendedByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Domain.License> { license });
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var billing = Substitute.For<Cmp.Modules.BillingDocuments.PublicApi.IBillingDocumentsApi>();
        billing.HasActiveCoverageAsync(CompanyId, SubscriptionId, Arg.Any<CancellationToken>())
            .Returns(true);
        var handler = new ReactivateLicensesByCompanyCommandHandler(licenses, billing, audit, clock);
        var result = await handler.Handle(new ReactivateLicensesByCompanyCommand(CompanyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        license.Status.ShouldBe(LicenseStatus.Active);
    }

    // U14b: reactivación selectiva (Doc 08 §6.2): sin cobertura pagada vigente
    // la licencia suspendida no se reactiva ni se extiende el período.
    [Fact]
    public async Task U14bReactivateByCompanySkipsLicensesWithoutActiveCoverage()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Suspend("mora", Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ListSuspendedByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Domain.License> { license });
        var billing = Substitute.For<Cmp.Modules.BillingDocuments.PublicApi.IBillingDocumentsApi>();
        billing.HasActiveCoverageAsync(CompanyId, SubscriptionId, Arg.Any<CancellationToken>())
            .Returns(false);
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new ReactivateLicensesByCompanyCommandHandler(licenses, billing, audit, clock);
        var result = await handler.Handle(new ReactivateLicensesByCompanyCommand(CompanyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        license.Status.ShouldBe(LicenseStatus.Suspended);
    }

    // U14c: sin licencias suspendidas no hay reactivación.
    [Fact]
    public async Task U14cReactivateByCompanyFailsWhenNothingSuspended()
    {
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ListSuspendedByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Domain.License>());
        var billing = Substitute.For<Cmp.Modules.BillingDocuments.PublicApi.IBillingDocumentsApi>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();

        var handler = new ReactivateLicensesByCompanyCommandHandler(licenses, billing, audit, clock);
        var result = await handler.Handle(new ReactivateLicensesByCompanyCommand(CompanyId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Licenses.NoneSuspended");
    }

    // ================================================================
    // U15: IssueLicenseCommandHandler emite licencia con suscripción activa.
    // ================================================================
    [Fact]
    public async Task U15IssueLicenseWithActiveSubscriptionEmitsLicense()
    {
        var subscription = ActiveSubscription();
        var subs = Substitute.For<ISubscriptionsApi>();
        subs.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var licenses = Substitute.For<ILicenseRepository>();
        var outbox = Substitute.For<IOutboxWriter>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new IssueLicenseCommandHandler(licenses, subs, outbox, audit, clock);
        var result = await handler.Handle(
            new IssueLicenseCommand(CompanyId, subscription.Id, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await outbox.Received(1).EnqueueAsync(
            Arg.Is<IntegrationEventEnvelope>(e => e.EventType == "LicenseActivated"),
            Arg.Any<CancellationToken>());
    }

    // ================================================================
    // U16: licencia duplicada activa → conflicto.
    // ================================================================
    [Fact]
    public async Task U16IssueDuplicateActiveLicenseFails()
    {
        var subscription = ActiveSubscription();
        var subs = Substitute.For<ISubscriptionsApi>();
        subs.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ExistsActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(true);
        var outbox = Substitute.For<IOutboxWriter>();
        var audit = Substitute.For<IAuditRecorder>();
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var handler = new IssueLicenseCommandHandler(licenses, subs, outbox, audit, clock);
        var result = await handler.Handle(
            new IssueLicenseCommand(CompanyId, subscription.Id, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.Type.ShouldBe(ErrorType.Conflict);
    }
}
