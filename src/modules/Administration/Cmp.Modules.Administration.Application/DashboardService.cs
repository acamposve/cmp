using Cmp.Modules.Administration.PublicApi;

namespace Cmp.Modules.Administration.Application;

/// <summary>
/// Casos de uso del dashboard administrativo (Doc 15 §5.2): vistas agregadas de
/// SOLO LECTURA (ningún endpoint muta estado de negocio, prueba I23) que agregan
/// contadores enteros de los módulos vía sus contratos públicos. INVARIANTE
/// (Doc 15 §5.2 regla 1): cero importes, ingresos, saldos o métricas financieras
/// (constitution §2.2); verificado por pruebas de arquitectura (U5/U9).
/// </summary>
public sealed class DashboardService(IDashboardCounterSource counters, IWorkerHealthProvider workerHealth)
{
    /// <summary>Resumen integral (Doc 15 §5.2): contadores enteros, jamás importes.</summary>
    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default)
    {
        var (activeCompanies, suspendedCompanies) = await counters.CountCompaniesAsync(ct);
        var (registeredInvoices, pendingInvoices, overdueInvoices) = await counters.CountInvoicesAsync(ct);
        var (totalUsers, _) = await counters.CountUsersAsync(ct);
        var (activeCredentials, _) = await counters.CountIntegrationsAsync(ct);
        var eventDistribution = await counters.GetEventDistributionAsync(ct);

        return new DashboardSummaryDto(
            ActiveCompanies: activeCompanies,
            SuspendedCompanies: suspendedCompanies,
            RegisteredInvoices: registeredInvoices,
            PendingInvoices: pendingInvoices,
            OverdueInvoices: overdueInvoices,
            ActiveSubscriptions: await counters.CountActiveSubscriptionsAsync(ct),
            ActiveLicenses: await counters.CountActiveLicensesAsync(ct),
            ActiveModules: await counters.CountActiveModulesAsync(ct),
            TotalUsers: totalUsers,
            CompaniesOverUserQuota: await counters.CountCompaniesOverUserQuotaAsync(ct),
            ActiveIntegrations: activeCredentials,
            EventsDelivered: eventDistribution.DeliveredLast24h,
            EventsPending: eventDistribution.Pending,
            DeadLetterCount: eventDistribution.DeadLetter);
    }

    /// <summary>Distribución de eventos (Doc 10): entregados, pendientes, Dead Letter.</summary>
    public Task<EventDistributionSummaryDto> GetEventDistributionAsync(CancellationToken ct = default)
        => counters.GetEventDistributionAsync(ct);

    /// <summary>Estado del Worker (Doc 15 §2.3 + §4, prueba I24).</summary>
    public Task<WorkerHealthDto> GetWorkerHealthAsync(CancellationToken ct = default)
        => workerHealth.GetHealthAsync(ct);
}
