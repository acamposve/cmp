using Cmp.Modules.Administration.Application;
using Cmp.Modules.Administration.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Administration.Tests;

/// <summary>Adaptador del contrato público IAdministrationApi y registro de latidos.</summary>
public sealed class AdministrationApiTests
{
    private readonly IDashboardCounterSource _counters = Substitute.For<IDashboardCounterSource>();
    private readonly IWorkerHealthProvider _workerHealth = Substitute.For<IWorkerHealthProvider>();

    [Fact]
    public async Task AdministrationApiDelegatesToDashboardService()
    {
        _counters.CountCompaniesAsync(Arg.Any<CancellationToken>()).Returns((2, 1));
        _counters.CountInvoicesAsync(Arg.Any<CancellationToken>()).Returns((0, 0, 0));
        _counters.CountUsersAsync(Arg.Any<CancellationToken>()).Returns((0, 0));
        _counters.CountIntegrationsAsync(Arg.Any<CancellationToken>()).Returns((0, 0));
        _counters.GetEventDistributionAsync(Arg.Any<CancellationToken>())
            .Returns(new EventDistributionSummaryDto(0, 0, 0, 0));
        _workerHealth.GetHealthAsync(Arg.Any<CancellationToken>())
            .Returns(new WorkerHealthDto(0, 0, false, DateTimeOffset.UtcNow));

        var dashboard = new DashboardService(_counters, _workerHealth);
        var api = new AdministrationApi(dashboard);

        var summary = await api.GetDashboardSummaryAsync();
        summary.ActiveCompanies.ShouldBe(2);

        var distribution = await api.GetEventDistributionAsync();
        distribution.DeliveredLast24h.ShouldBe(0);

        var health = await api.GetWorkerHealthAsync();
        health.IsHealthy.ShouldBeFalse();
    }

    [Fact]
    public async Task WorkerHeartbeatRegistryTracksActiveInstances()
    {
        var registry = new WorkerHeartbeatRegistry(TimeProvider.System);

        // Sin latidos: no hay instancias activas.
        var empty = await registry.GetHealthAsync();
        empty.ActiveInstances.ShouldBe(0);
        empty.IsHealthy.ShouldBeFalse();

        // Con latido reciente: instancia activa y sana.
        var instanceId = Guid.CreateVersion7();
        registry.RecordHeartbeat(instanceId);
        var healthy = await registry.GetHealthAsync();
        healthy.ActiveInstances.ShouldBe(1);
        healthy.IsHealthy.ShouldBeTrue();

        // Apagado ordenado: el latido se elimina y la instancia deja de contar.
        registry.RemoveHeartbeat(instanceId).ShouldBeTrue();
        var afterRemoval = await registry.GetHealthAsync();
        afterRemoval.ActiveInstances.ShouldBe(0);
    }
}
