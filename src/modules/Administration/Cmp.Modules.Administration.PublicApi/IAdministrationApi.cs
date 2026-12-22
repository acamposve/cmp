namespace Cmp.Modules.Administration.PublicApi;

/// <summary>
/// Contrato público en memoria del dashboard administrativo (Doc 15 §6.1, Doc 01 §4.2).
/// Vistas agregadas de solo lectura (Doc 15 §5.2), sin importes ni métricas
/// financieras: todos los campos son contadores enteros (constitution §2.2).
/// </summary>
public interface IAdministrationApi
{
    /// <summary>Resumen operativo global para el dashboard (contadores enteros, jamás importes).</summary>
    Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default);

    /// <summary>Distribución de eventos: entregados, pendientes, Dead Letter (Doc 10).</summary>
    Task<EventDistributionSummaryDto> GetEventDistributionAsync(CancellationToken ct = default);

    /// <summary>Estado de salud del Worker y sus jobs (Doc 15 §2.3 + §4).</summary>
    Task<WorkerHealthDto> GetWorkerHealthAsync(CancellationToken ct = default);
}

/// <summary>
/// Resumen integral del dashboard (Doc 15 §6.1). INVARIANTE (Doc 15 §5.2 regla 1):
/// todos los campos son contadores enteros; ningún DTO contiene campos monetarios
/// (verificado por pruebas de arquitectura, Doc 15 §6.4 U9).
/// </summary>
public sealed record DashboardSummaryDto(
    int ActiveCompanies,
    int SuspendedCompanies,
    int RegisteredInvoices,
    int PendingInvoices,
    int OverdueInvoices,
    int ActiveSubscriptions,
    int ActiveLicenses,
    int ActiveModules,
    int TotalUsers,
    int CompaniesOverUserQuota,
    int ActiveIntegrations,
    int EventsDelivered,
    int EventsPending,
    int DeadLetterCount);

/// <summary>Distribución de eventos (Doc 15 §6.1, Doc 10).</summary>
public sealed record EventDistributionSummaryDto(
    int DeliveredLast24h, int Pending, int DeadLetter, double AverageDeliverySeconds);

/// <summary>Estado de salud del Worker y sus jobs (Doc 15 §6.1, §2.3 + §4).</summary>
public sealed record WorkerHealthDto(
    int ActiveInstances, int RunningJobs, bool IsHealthy, DateTimeOffset LastHeartbeatUtc);
