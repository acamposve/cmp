using Cmp.Modules.Administration.PublicApi;

namespace Cmp.Modules.Administration.Application;

/// <summary>
/// Implementación del contrato público del dashboard (Doc 15 §6.1). Delega en el
/// DashboardService; solo lectura (Doc 15 §5.2 regla 2).
/// </summary>
public sealed class AdministrationApi(DashboardService dashboard) : IAdministrationApi
{
    public Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default)
        => dashboard.GetDashboardSummaryAsync(ct);

    public Task<EventDistributionSummaryDto> GetEventDistributionAsync(CancellationToken ct = default)
        => dashboard.GetEventDistributionAsync(ct);

    public Task<WorkerHealthDto> GetWorkerHealthAsync(CancellationToken ct = default)
        => dashboard.GetWorkerHealthAsync(ct);
}
