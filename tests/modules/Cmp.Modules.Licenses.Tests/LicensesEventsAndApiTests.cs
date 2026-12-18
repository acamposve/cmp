using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Licenses.Tests;

/// <summary>
/// Cobertura de eventos de dominio, mapeadores y LicensesApi (Doc 07 §5.3).
/// </summary>
public sealed class LicensesEventsAndApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();

    // ================================================================
    // U17: los eventos de dominio exponen sus propiedades (trazabilidad).
    // ================================================================
    [Fact]
    public void U17LicenseDomainEventsExposeProperties()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var activated = license.DomainEvents.OfType<LicenseActivatedDomainEvent>().Single();
        activated.LicenseId.ShouldBe(license.Id.Value);
        activated.CompanyId.ShouldBe(CompanyId);
        activated.OccurredAtUtc.ShouldBe(Now);
        activated.SubscriptionId.ShouldBe(SubscriptionId);

        license.Suspend("mora", Now.AddHours(1));
        var suspended = license.DomainEvents.OfType<LicenseSuspendedDomainEvent>().Single();
        suspended.Reason.ShouldBe("mora");
        suspended.OccurredAtUtc.ShouldBe(Now.AddHours(1));

        license.Reactivate(Now.AddHours(2));
        var reactivated = license.DomainEvents.OfType<LicenseReactivatedDomainEvent>().Single();
        reactivated.LicenseId.ShouldBe(license.Id.Value);

        license.Revoke("fraude", Now.AddHours(3));
        var revoked = license.DomainEvents.OfType<LicenseRevokedDomainEvent>().Single();
        revoked.Reason.ShouldBe("fraude");
        revoked.OccurredAtUtc.ShouldBe(Now.AddHours(3));
    }

    // ================================================================
    // U18: los envelopes de integración llevan los datos del contrato v1.
    // ================================================================
    [Fact]
    public void U18LicenseEventEnvelopesCarryContractPayload()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        var activated = LicenseEventEnvelope.LicenseActivated(license, Now);
        activated.EventType.ShouldBe("LicenseActivated");
        activated.CompanyId.ShouldBe(CompanyId);
        activated.Priority.ShouldBe(EventPriority.Normal);

        license.Suspend("mora", Now.AddHours(1));
        var suspended = LicenseEventEnvelope.LicenseSuspended(license, "mora", Now.AddHours(1));
        suspended.EventType.ShouldBe("LicenseSuspended");
        suspended.Priority.ShouldBe(EventPriority.HighPriorityRevocation);
        suspended.Payload.RootElement.GetProperty("licenseId").GetGuid().ShouldBe(license.Id.Value);
        suspended.Payload.RootElement.GetProperty("reason").GetString().ShouldBe("mora");

        var revoked = LicenseEventEnvelope.LicenseRevoked(license, "fraude", Now.AddHours(2));
        revoked.Priority.ShouldBe(EventPriority.HighPriorityRevocation);
        revoked.Payload.RootElement.GetProperty("reason").GetString().ShouldBe("fraude");
    }

    // ================================================================
    // U19: LicensesApi.GetByCompanyAndProductAsync mapea el resumen.
    // ================================================================
    [Fact]
    public async Task U19LicensesApiGetByCompanyAndProductMapsSummary()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(license);

        var api = new LicensesApi(
            licenses, Substitute.For<ISubscriptionsApi>(), Substitute.For<Cmp.Modules.Products.PublicApi.IProductsApi>(),
            Substitute.For<ILicenseLeaseSigner>(), Substitute.For<Cmp.BuildingBlocks.Application.IAuditRecorder>(),
            Substitute.For<Cmp.BuildingBlocks.Domain.IClock>());
        var summary = await api.GetByCompanyAndProductAsync(CompanyId, ProductId, CancellationToken.None);

        summary.ShouldNotBeNull();
        summary.Status.ShouldBe("Active");
    }

    // U19c: listado por empresa+producto para el Sync Digest (incluye estados no activos).
    [Fact]
    public async Task U19cLicensesApiListsAllProductLicenses()
    {
        var suspended = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        suspended.Suspend("mora", Now.AddHours(1));
        var otherProduct = License.Activate(CompanyId, Guid.CreateVersion7(), Guid.CreateVersion7(), Now);
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.ListByCompanyAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new List<Domain.License> { otherProduct, suspended });

        var api = new LicensesApi(
            licenses, Substitute.For<ISubscriptionsApi>(), Substitute.For<Cmp.Modules.Products.PublicApi.IProductsApi>(),
            Substitute.For<ILicenseLeaseSigner>(), Substitute.For<Cmp.BuildingBlocks.Application.IAuditRecorder>(),
            Substitute.For<Cmp.BuildingBlocks.Domain.IClock>());

        var result = await api.ListByCompanyAndProductAsync(CompanyId, ProductId, CancellationToken.None);

        result.ShouldHaveSingleItem().Status.ShouldBe("Suspended");
    }

    // U19b: actividad comercial vigente (Doc 08 §5.1) delega en el repositorio.
    [Fact]
    public async Task U19bLicensesApiReportsActiveCommercialActivity()
    {
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.HasActiveByCompanyAsync(CompanyId, Arg.Any<CancellationToken>()).Returns(true);

        var api = new LicensesApi(
            licenses, Substitute.For<ISubscriptionsApi>(), Substitute.For<Cmp.Modules.Products.PublicApi.IProductsApi>(),
            Substitute.For<ILicenseLeaseSigner>(), Substitute.For<Cmp.BuildingBlocks.Application.IAuditRecorder>(),
            Substitute.For<Cmp.BuildingBlocks.Domain.IClock>());

        (await api.HasActiveCommercialActivityAsync(CompanyId, CancellationToken.None)).ShouldBeTrue();
    }

    // ================================================================
    // U20: GetLicenseByCompanyAndProductQueryHandler devuelve null si no hay.
    // ================================================================
    [Fact]
    public async Task U20GetLicenseByCompanyAndProductReturnsNullWhenMissing()
    {
        var licenses = Substitute.For<ILicenseRepository>();
        licenses.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns((License?)null);

        var handler = new GetLicenseByCompanyAndProductQueryHandler(licenses);
        var result = await handler.Handle(
            new GetLicenseByCompanyAndProductQuery(CompanyId, ProductId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeNull();
    }

    // ================================================================
    // U21: SignedLeaseRequest expone todos los claims del contrato (Doc 07 §4.2).
    // ================================================================
    [Fact]
    public void U21SignedLeaseRequestCarriesAllClaims()
    {
        var modules = new[] { Guid.CreateVersion7().ToString() };
        var capabilities = new[] { "presencia-web.sitios.publicar" };
        var request = new SignedLeaseRequest(
            Guid.CreateVersion7(), CompanyId, ProductId, SubscriptionId,
            25, modules, capabilities, Now);

        request.LicenseId.ShouldNotBe(Guid.Empty);
        request.CompanyId.ShouldBe(CompanyId);
        request.ProductId.ShouldNotBe(Guid.Empty);
        request.SubscriptionId.ShouldNotBe(Guid.Empty);
        request.UserQuotaLimit.ShouldBe(25);
        request.EnabledModules.ShouldBe(modules);
        request.ApprovedCapabilities.ShouldBe(capabilities);
        request.IssuedAtUtc.ShouldBe(Now);
        request.IssuedAtUtc.Add(SignedLeaseRequest.MaxTtl).ShouldBe(Now.AddHours(72));
    }
}
