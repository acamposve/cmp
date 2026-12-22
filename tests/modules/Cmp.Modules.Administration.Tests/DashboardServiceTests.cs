using Cmp.Modules.Administration.Application;
using Cmp.Modules.Administration.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Administration.Tests;

/// <summary>
/// U8-U9 (Doc 15 §5.2): el dashboard agrega SOLO contadores enteros vía los
/// contratos públicos de los demás módulos; cero importes (constitution §2.2).
/// </summary>
public sealed class DashboardServiceTests
{
    private readonly IDashboardCounterSource _counters = Substitute.For<IDashboardCounterSource>();
    private readonly IWorkerHealthProvider _workerHealth = Substitute.For<IWorkerHealthProvider>();

    private DashboardService CreateService() => new(_counters, _workerHealth);

    [Fact]
    public async Task GetDashboardSummaryAsyncAggregatesCountersFromPorts()
    {
        // U8: el resumen agrega los contadores de todos los puertos (Doc 15 §5.2).
        _counters.CountCompaniesAsync(Arg.Any<CancellationToken>())
            .Returns((Active: 12, Suspended: 3));
        _counters.CountInvoicesAsync(Arg.Any<CancellationToken>())
            .Returns((Registered: 100, Pending: 8, Overdue: 2));
        _counters.CountActiveSubscriptionsAsync(Arg.Any<CancellationToken>()).Returns(12);
        _counters.CountActiveLicensesAsync(Arg.Any<CancellationToken>()).Returns(30);
        _counters.CountActiveModulesAsync(Arg.Any<CancellationToken>()).Returns(9);
        _counters.CountUsersAsync(Arg.Any<CancellationToken>()).Returns((Total: 45, Active: 40));
        _counters.CountCompaniesOverUserQuotaAsync(Arg.Any<CancellationToken>()).Returns(1);
        _counters.CountIntegrationsAsync(Arg.Any<CancellationToken>())
            .Returns((ActiveCredentials: 5, ConnectedProducts: 3));
        _counters.GetEventDistributionAsync(Arg.Any<CancellationToken>())
            .Returns(new EventDistributionSummaryDto(100, 4, 2, 1.5));

        var service = CreateService();
        var summary = await service.GetDashboardSummaryAsync();

        summary.ActiveCompanies.ShouldBe(12);
        summary.SuspendedCompanies.ShouldBe(3);
        summary.RegisteredInvoices.ShouldBe(100);
        summary.PendingInvoices.ShouldBe(8);
        summary.OverdueInvoices.ShouldBe(2);
        summary.ActiveSubscriptions.ShouldBe(12);
        summary.ActiveLicenses.ShouldBe(30);
        summary.ActiveModules.ShouldBe(9);
        summary.TotalUsers.ShouldBe(45);
        summary.CompaniesOverUserQuota.ShouldBe(1);
        summary.ActiveIntegrations.ShouldBe(5);
        summary.EventsDelivered.ShouldBe(100);
        summary.EventsPending.ShouldBe(4);
        summary.DeadLetterCount.ShouldBe(2);
    }

    [Fact]
    public async Task GetDashboardSummaryAsyncContainsOnlyIntegerCounters()
    {
        // U9 (constitution §2.2, Doc 15 §5.2 regla 1): todas las propiedades del
        // resumen son enteros — cero importes, saldos o métricas financieras.
        _counters.CountCompaniesAsync(Arg.Any<CancellationToken>()).Returns((1, 0));
        _counters.CountInvoicesAsync(Arg.Any<CancellationToken>()).Returns((0, 0, 0));
        _counters.CountUsersAsync(Arg.Any<CancellationToken>()).Returns((0, 0));
        _counters.CountIntegrationsAsync(Arg.Any<CancellationToken>()).Returns((0, 0));
        _counters.GetEventDistributionAsync(Arg.Any<CancellationToken>())
            .Returns(new EventDistributionSummaryDto(0, 0, 0, 0));

        var service = CreateService();
        var summary = await service.GetDashboardSummaryAsync();

        var propertyTypes = typeof(DashboardSummaryDto)
            .GetProperties()
            .Select(p => p.PropertyType)
            .ToList();

        propertyTypes.ShouldAllBe(t => t == typeof(int),
            "el dashboard solo expone contadores enteros (cero importes)");
        propertyTypes.Count.ShouldBe(14);
    }

    [Fact]
    public async Task GetWorkerHealthAsyncReturnsProviderHealth()
    {
        // U10: el estado del Worker proviene del proveedor de latidos (Doc 15 §2.3).
        _workerHealth.GetHealthAsync(Arg.Any<CancellationToken>())
            .Returns(new WorkerHealthDto(ActiveInstances: 2, RunningJobs: 7,
                IsHealthy: true, LastHeartbeatUtc: DateTimeOffset.UtcNow));

        var service = CreateService();
        var health = await service.GetWorkerHealthAsync();

        health.ActiveInstances.ShouldBe(2);
        health.RunningJobs.ShouldBe(7);
        health.IsHealthy.ShouldBeTrue();
    }
}
