namespace Cmp.Modules.SecurityIncidents.PublicApi;

/// <summary>Severidad de un incidente (contrato público, Doc 14 §5.1).</summary>
public enum SecurityIncidentSeverity
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>Origen de la detección (contrato público, Doc 14 §5.1).</summary>
public enum SecurityIncidentSource
{
    AutomatedDetection,
    AuditChainVerification,
    DocumentIntegrityCheck,
    ManualReport,
}

/// <summary>Estado del incidente (Doc 14 §5.1).</summary>
public enum SecurityIncidentStatus
{
    Detectado,
    EnInvestigacion,
    EnMitigacion,
    Resuelto,
    Cerrado,
}

/// <summary>
/// Contrato público del módulo SecurityIncidents (Doc 14 §5.1): apertura de
/// incidentes desde otros módulos (verificación de cadena de auditoría, integridad
/// documental, detección de anomalías) sin acoplarse a las capas internas.
/// </summary>
public interface ISecurityIncidentsApi
{
    /// <summary>
    /// Abre un incidente (Doc 14 §5.1 regla 1): deduplica por <paramref name="dedupeKey"/>
    /// si ya existe un incidente abierto para la misma señal; devuelve el
    /// identificador del incidente (nuevo o existente).
    /// </summary>
    Task<Guid> OpenAsync(SecurityIncidentDraft draft, CancellationToken ct = default);

    /// <summary>Registra una señal de detección cruda (sin PII) para el pipeline (Doc 14 §3.3).</summary>
    Task RecordSignalAsync(SecuritySignalDraft signal, CancellationToken ct = default);
}

/// <summary>Borrador de apertura de incidente (Doc 14 §5.1). Título sin PII ni secretos.</summary>
public sealed record SecurityIncidentDraft(
    string Title,
    SecurityIncidentSeverity Severity,
    SecurityIncidentSource Source,
    Guid? AffectedCompanyId,
    string? DedupeKey = null);

/// <summary>Señal de seguridad cruda (Doc 14 §3.3). ActorKey es hash/identificador técnico.</summary>
public sealed record SecuritySignalDraft(
    string SignalType,
    string ActorKey,
    Guid? CompanyId,
    Guid? UserId,
    DateTimeOffset OccurredAt,
    Guid CorrelationId);
