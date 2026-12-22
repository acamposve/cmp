using Cmp.Modules.Administration.PublicApi;

namespace Cmp.Modules.Administration.Application;

/// <summary>
/// Puertos de lectura del dashboard (Doc 15 §5.2 regla 2): el dashboard agrega
/// consultas de los módulos vía sus contratos públicos (Doc 01 §4.2); jamás
/// consulta tablas de otros módulos (Doc 01 §4.5). Cada puerto expone SOLO
/// contadores enteros (constitution §2.2, Doc 15 §5.2 regla 1).
/// </summary>
public interface IDashboardCounterSource
{
    /// <summary>Empresas activas y suspendidas (Companies, Doc 03).</summary>
    Task<(int Active, int Suspended)> CountCompaniesAsync(CancellationToken ct = default);

    /// <summary>Facturas registradas, pendientes y vencidas (contadores, jamás importes, Doc 15 §5.2).</summary>
    Task<(int Registered, int Pending, int Overdue)> CountInvoicesAsync(CancellationToken ct = default);

    /// <summary>Suscripciones activas (Doc 07).</summary>
    Task<int> CountActiveSubscriptionsAsync(CancellationToken ct = default);

    /// <summary>Licencias activas (Doc 07).</summary>
    Task<int> CountActiveLicensesAsync(CancellationToken ct = default);

    /// <summary>Módulos activos del catálogo (Doc 06).</summary>
    Task<int> CountActiveModulesAsync(CancellationToken ct = default);

    /// <summary>Usuarios totales y activos (Doc 04, sin PII: solo contadores).</summary>
    Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default);

    /// <summary>Empresas sobre su cupo de usuarios (Doc 03 §5.2).</summary>
    Task<int> CountCompaniesOverUserQuotaAsync(CancellationToken ct = default);

    /// <summary>Credenciales M2M activas y productos conectados (Doc 09).</summary>
    Task<(int ActiveCredentials, int ConnectedProducts)> CountIntegrationsAsync(CancellationToken ct = default);

    /// <summary>Distribución de eventos (Doc 10): entregados 24h, pendientes, Dead Letter.</summary>
    Task<EventDistributionSummaryDto> GetEventDistributionAsync(CancellationToken ct = default);
}

/// <summary>
/// Puerto de salud del Worker (Doc 15 §2.3 + §4): instancias activas, jobs en
/// ejecución y último latido. La implementación por defecto usa el registro en
/// memoria de latidos; el Worker real reporta su latido en despliegue.
/// </summary>
public interface IWorkerHealthProvider
{
    Task<WorkerHealthDto> GetHealthAsync(CancellationToken ct = default);
}
