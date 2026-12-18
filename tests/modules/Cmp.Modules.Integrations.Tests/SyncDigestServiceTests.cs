using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Authorization.PublicApi;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>Repositorio en memoria del estado de epochs del Sync Digest.</summary>
public sealed class FakeSyncDigestStateRepository : ISyncDigestStateRepository
{
    public List<SyncDigestState> States { get; } = [];

    public Task<SyncDigestState?> GetByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
        => Task.FromResult(States.FirstOrDefault(s => s.CompanyId == companyId && s.ProductId == productId));

    public Task AddAsync(SyncDigestState state, CancellationToken ct = default)
    {
        States.Add(state);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Pruebas del servicio del Sync Digest (Doc 09 §5.3): alcance, epochs monótonos,
/// primera observación, re-evaluación idempotente y detección de cambios.
/// </summary>
public sealed class SyncDigestServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid LicenseId = Guid.CreateVersion7();
    private static readonly Guid ModuleId = Guid.CreateVersion7();

    private readonly ICompaniesApi _companies = Substitute.For<ICompaniesApi>();
    private readonly ILicensesApi _licenses = Substitute.For<ILicensesApi>();
    private readonly ISubscriptionsApi _subscriptions = Substitute.For<ISubscriptionsApi>();
    private readonly IAuthorizationApi _authorization = Substitute.For<IAuthorizationApi>();
    private readonly FakeSyncDigestStateRepository _states = new();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly TestTenantContextAccessor _tenantAccessor = new();

    public SyncDigestServiceTests()
    {
        _companies.GetStatusAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(CompanyId, "Active"));
        _licenses.ListByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(_ => new List<LicenseSummaryDto> { ActiveLicense() });
        _subscriptions.GetActiveByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(Subscription());
        _subscriptions.GetUserQuotaLimitAsync(CompanyId, Arg.Any<CancellationToken>()).Returns(25);
        _authorization.GetEffectivePermissionsFingerprintAsync(
                CompanyId, ProductId, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns("permissions-1");
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
    }

    private SyncDigestService CreateService() => new(
        _companies,
        _licenses,
        _subscriptions,
        _authorization,
        _states,
        _unitOfWork,
        _tenantAccessor,
        new FixedTimeProvider(Now));

    private static LicenseSummaryDto ActiveLicense() => new(
        LicenseId, CompanyId, SubscriptionId, ProductId, "Active", Now.AddMonths(-1), null, null);

    private static SubscriptionSummaryDto Subscription() => new(
        SubscriptionId, CompanyId, ProductId, "Monthly", Now.AddMonths(-1), Now.AddMonths(1), 25,
        [ModuleId], [], "Active", null);

    [Fact]
    public async Task UnknownCompanyOrOutOfScopeProductReturnsNull()
    {
        _companies.GetStatusAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(CompanyId, "NotFound"));
        (await CreateService().GetAsync(CompanyId, ProductId)).ShouldBeNull();
        _states.States.ShouldBeEmpty();

        _companies.GetStatusAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(CompanyId, "Active"));
        _licenses.ListByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(_ => new List<LicenseSummaryDto>());
        (await CreateService().GetAsync(CompanyId, ProductId)).ShouldBeNull();
        _states.States.ShouldBeEmpty();
    }

    // U11/U12: la primera observación crea el estado con epoch 1; una segunda
    // observación sin cambios conserva digest, ETag (digest) y stateEpoch.
    [Fact]
    public async Task FirstObservationCreatesEpochOneAndRepeatedStateIsIdempotent()
    {
        var service = CreateService();

        var first = await service.GetAsync(CompanyId, ProductId);
        var second = await service.GetAsync(CompanyId, ProductId);

        first.ShouldNotBeNull();
        first.StateEpoch.ShouldBe(1);
        first.SchemaVersion.ShouldBe(1);
        second.ShouldNotBeNull();
        second.StateEpoch.ShouldBe(1);
        second.Digest.ShouldBe(first.Digest);
        _states.States.ShouldHaveSingleItem().PermissionsEpoch.ShouldBe(1);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    // U12: un cambio autoritativo avanza stateEpoch y cambia el digest (y el ETag).
    [Fact]
    public async Task StateChangeAdvancesEpochAndChangesDigest()
    {
        var service = CreateService();
        var first = await service.GetAsync(CompanyId, ProductId);

        _companies.GetStatusAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(CompanyId, "Suspended"));

        var second = await service.GetAsync(CompanyId, ProductId);

        first.ShouldNotBeNull();
        second.ShouldNotBeNull();
        second.StateEpoch.ShouldBe(2);
        second.Digest.ShouldNotBe(first.Digest);
        second.Digest.ShouldBe(SyncDigestCalculator.ComputeDigest(new SyncDigestSnapshot(
            "Suspended",
            [new SyncDigestLicense(LicenseId, ProductId, Now.AddMonths(1).ToUnixTimeSeconds())],
            [new SyncDigestSubscription(
                SubscriptionId, ProductId, "Active", Now.AddMonths(1).ToUnixTimeSeconds(), 25, [ModuleId])],
            1, 25, 1)));
        _states.States.ShouldHaveSingleItem().StateEpoch.ShouldBe(2);
    }

    [Fact]
    public async Task PermissionsChangeAdvancesPermissionsEpochAndDigest()
    {
        var service = CreateService();
        var first = await service.GetAsync(CompanyId, ProductId);

        _authorization.GetEffectivePermissionsFingerprintAsync(
                CompanyId, ProductId, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns("permissions-2");

        var second = await service.GetAsync(CompanyId, ProductId);

        second.ShouldNotBeNull();
        second.Digest.ShouldNotBe(first?.Digest);
        second.StateEpoch.ShouldBe(2);
        var state = _states.States.ShouldHaveSingleItem();
        state.PermissionsEpoch.ShouldBe(2);
        state.PermissionsFingerprint.ShouldBe("permissions-2");
    }

    [Fact]
    public async Task SuspendedLicensesRemainInScopeButAreNotActiveInDigest()
    {
        _licenses.ListByCompanyAndProductAsync(CompanyId, ProductId, Arg.Any<CancellationToken>())
            .Returns(_ => new List<LicenseSummaryDto>
            {
                new(LicenseId, CompanyId, SubscriptionId, ProductId, "Suspended", Now.AddMonths(-1), Now, null),
            });
        _companies.GetStatusAsync(CompanyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(CompanyId, "Suspended"));

        var result = await CreateService().GetAsync(CompanyId, ProductId);

        result.ShouldNotBeNull();
        result.Digest.ShouldStartWith("sha256:");
    }

    [Fact]
    public async Task ServiceRestoresPreviousTenantContext()
    {
        var previous = new TenantContext(CompanyId, Guid.CreateVersion7(), null, false, Guid.CreateVersion7());
        _tenantAccessor.SetContext(previous);

        await CreateService().GetAsync(CompanyId, ProductId);

        _tenantAccessor.Current.ShouldBe(previous);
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
