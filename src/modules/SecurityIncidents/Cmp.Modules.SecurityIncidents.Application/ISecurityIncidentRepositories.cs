using Cmp.Modules.SecurityIncidents.Domain;

namespace Cmp.Modules.SecurityIncidents.Application;

/// <summary>
/// Puertos de persistencia del módulo SecurityIncidents (Doc 14 §4-5). La
/// implementación vive en Infrastructure; Application solo define el contrato.
/// </summary>
public interface ISecurityIncidentRepository
{
    Task<SecurityIncident?> GetByIdAsync(SecurityIncidentId id, CancellationToken ct = default);

    /// <summary>Busca un incidente ABIERTO con la misma clave de deduplicación (Doc 14 §5.1 regla 1).</summary>
    Task<SecurityIncident?> FindOpenByDedupeKeyAsync(string dedupeKey, CancellationToken ct = default);

    Task<IReadOnlyList<SecurityIncident>> ListAsync(IncidentListFilter filter, CancellationToken ct = default);

    Task AddAsync(SecurityIncident incident, CancellationToken ct = default);

    Task UpdateAsync(SecurityIncident incident, CancellationToken ct = default);
}

/// <summary>Filtros de listado de incidentes (Doc 14 §5.2).</summary>
public sealed record IncidentListFilter(
    IncidentStatus? Status,
    IncidentSeverity? Severity,
    Guid? AffectedCompanyId,
    int Limit);

/// <summary>
/// Almacén append-only de señales de detección (Doc 14 §3.3): cada señal registra
/// tipo, clave de actor (hash, sin PII) y marca temporal. Retención 90 días
/// (constitution §18.1); la purga la ejecuta el Worker.
/// </summary>
public interface IDetectionSignalRepository
{
    Task AddAsync(DetectionSignal signal, CancellationToken ct = default);

    /// <summary>Cuenta señales de un tipo para una clave de actor dentro de la ventana.</summary>
    Task<int> CountRecentAsync(string signalType, string actorKey, TimeSpan window, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Claves de actor que superan el umbral en la ventana (Doc 14 §3.3).</summary>
    Task<IReadOnlyList<DetectionSignalOffender>> ListOffendersAsync(string signalType, int threshold, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default);

    /// <summary>Elimina señales anteriores al corte y devuelve el número eliminado (retención 90d).</summary>
    Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);
}

/// <summary>Clave de actor que superó un umbral de detección (sin PII, Doc 14 §3.3).</summary>
public sealed record DetectionSignalOffender(string ActorKey, Guid? CompanyId, Guid? UserId);

/// <summary>Señal de seguridad cruda registrada por el pipeline (Doc 14 §3.3).</summary>
public sealed record DetectionSignal(
    string SignalType,
    string ActorKey,
    Guid? CompanyId,
    Guid? UserId,
    DateTimeOffset OccurredAt,
    Guid CorrelationId);
