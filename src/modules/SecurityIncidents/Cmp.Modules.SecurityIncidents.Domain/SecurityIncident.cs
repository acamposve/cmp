using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.SecurityIncidents.Domain;

/// <summary>Identificador fuerte de incidente de seguridad (UUID v7, Doc 14 §4.1).</summary>
public sealed record SecurityIncidentId
{
    public Guid Value { get; }

    private SecurityIncidentId(Guid value)
    {
        Value = value;
    }

    public static SecurityIncidentId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de incidente no puede ser vacío.", nameof(value));
        }

        return new SecurityIncidentId(value);
    }

    public override string ToString() => Value.ToString();
}

/// <summary>Severidad del incidente (Doc 14 §4.2 regla 2, constitution §18).</summary>
public enum IncidentSeverity
{
    /// <summary>Anomalía contenida, sin exposición.</summary>
    Low,

    /// <summary>Exposición limitada o intento repetido.</summary>
    Medium,

    /// <summary>Compromiso de credencial o acceso cruzado confirmado.</summary>
    High,

    /// <summary>Rotura de cadena de auditoría, exfiltración de PII, tampering de documentos.</summary>
    Critical,
}

/// <summary>Ciclo de vida del incidente (Doc 14 §4.2, constitution §18).</summary>
public enum IncidentStatus
{
    /// <summary>Detectado (apertura, automática o manual).</summary>
    Detectado,

    /// <summary>En investigación (asignado a un responsable).</summary>
    EnInvestigacion,

    /// <summary>En mitigación (acciones de contención en curso).</summary>
    EnMitigacion,

    /// <summary>Mitigado y verificado.</summary>
    Resuelto,

    /// <summary>Cerrado con lecciones aprendidas (post-mortem).</summary>
    Cerrado,
}

/// <summary>Origen de la detección del incidente (Doc 14 §4.1).</summary>
public enum IncidentSource
{
    /// <summary>Pipeline de detección de anomalías (Doc 14 §3.3).</summary>
    AutomatedDetection,

    /// <summary>Rotura de cadena de auditoría (Doc 11 §4.3).</summary>
    AuditChainVerification,

    /// <summary>Corrupción SHA-256 en bucket (Doc 12 §4.5).</summary>
    DocumentIntegrityCheck,

    /// <summary>Reporte manual (usuario, admin, externo).</summary>
    ManualReport,
}

/// <summary>
/// Entrada de la cronología append-only del incidente (Doc 14 §4.1): cada entrada
/// se agrega y jamás se modifica; el historial completo es la evidencia del manejo
/// del incidente (constitution §18). Descripción sin PII ni datos restringidos.
/// </summary>
public sealed record IncidentTimelineEntry(
    Guid EntryId,
    DateTimeOffset OccurredAt,
    Guid ActorId,
    string Entry);

/// <summary>
/// Incidente de seguridad (Doc 14 §4.1, constitution §18): severidad, responsable,
/// cronología append-only, acciones, evidencias y seguimiento. Los incidentes se
/// conservan de forma PERMANENTE (constitution §18.1) y se diferencian estructuralmente
/// de los errores operativos de integración (cmp_events.dead_letter_messages, Doc 10 §5.5).
/// Título y entradas sin PII ni datos restringidos (constitution §14 y §17.1).
/// </summary>
public sealed class SecurityIncident : AggregateRoot<SecurityIncidentId>
{
    private readonly List<IncidentTimelineEntry> _timeline = [];
    private readonly List<string> _actions = [];
    private readonly List<Guid> _evidence = [];

    private SecurityIncident(SecurityIncidentId id) : base(id)
    {
    }

    public string Title { get; private set; } = null!;

    public IncidentSeverity Severity { get; private set; }

    public IncidentStatus Status { get; private set; }

    public IncidentSource Source { get; private set; }

    /// <summary>Empresa afectada; null para incidentes de plataforma (Doc 14 §4.1 regla 4).</summary>
    public Guid? AffectedCompanyId { get; private set; }

    /// <summary>Clave de deduplicación de la señal (source + dedupeKey, Doc 14 §5.1 regla 1).</summary>
    public string? DedupeKey { get; private set; }

    /// <summary>Responsable (obligatorio desde EnInvestigacion, Doc 14 §4.2 regla 3).</summary>
    public Guid? AssignedToUserId { get; private set; }

    public DateTimeOffset DetectedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Notas de post-mortem obligatorias para cerrar (Doc 14 §5.2: 400 sin post-mortem).</summary>
    public string? PostMortemNotes { get; private set; }

    /// <summary>Cronología append-only (constitution §18: evidencia del manejo).</summary>
    public IReadOnlyList<IncidentTimelineEntry> Timeline => _timeline.AsReadOnly();

    public IReadOnlyList<string> ActionsTaken => _actions.AsReadOnly();

    public IReadOnlyList<Guid> EvidenceDocumentIds => _evidence.AsReadOnly();

    /// <summary>
    /// Abre un incidente (Doc 14 §4.2): detección automática o reporte manual.
    /// El título es obligatorio; su sanitización (PII/secretos) la aplica la capa
    /// de aplicación antes de invocar (constitution §14 y §17.1).
    /// </summary>
    public static SecurityIncident Open(
        string title,
        IncidentSeverity severity,
        IncidentSource source,
        Guid? affectedCompanyId,
        DateTimeOffset detectedAtUtc,
        string? dedupeKey = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("El título del incidente es obligatorio.", nameof(title));
        }

        var incident = new SecurityIncident(SecurityIncidentId.From(Guid.CreateVersion7()))
        {
            Title = title.Trim(),
            Severity = severity,
            Status = IncidentStatus.Detectado,
            Source = source,
            AffectedCompanyId = affectedCompanyId,
            DetectedAt = detectedAtUtc,
            DedupeKey = string.IsNullOrWhiteSpace(dedupeKey) ? null : dedupeKey.Trim(),
        };

        incident._timeline.Add(new IncidentTimelineEntry(
            Guid.CreateVersion7(), detectedAtUtc, Guid.Empty, "Incidente abierto (detección)."));
        return incident;
    }

    /// <summary>Asigna un responsable (Doc 14 §4.2 regla 3); permitido antes de cerrar.</summary>
    public void AssignTo(Guid userId, DateTimeOffset occurredAtUtc)
    {
        EnsureNotClosed();
        if (userId == Guid.Empty)
        {
            throw new InvalidOperationException("El responsable del incidente es obligatorio.");
        }

        AssignedToUserId = userId;
        AddTimeline(userId, occurredAtUtc, "Responsable asignado.");
    }

    /// <summary>Inicia la investigación; exige responsable asignado (Doc 14 §4.2 regla 3).</summary>
    public void StartInvestigation(Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureNotClosed();
        if (AssignedToUserId is null)
        {
            throw new InvalidOperationException("No se puede investigar sin responsable asignado (Doc 14 §4.2 regla 3).");
        }

        if (Status is not (IncidentStatus.Detectado or IncidentStatus.EnMitigacion))
        {
            throw new InvalidOperationException($"Transición inválida: {Status} → EnInvestigacion.");
        }

        Status = IncidentStatus.EnInvestigacion;
        AddTimeline(actorId, occurredAtUtc, "Investigación iniciada.");
    }

    /// <summary>Inicia la mitigación registrando la acción de contención (Doc 14 §3.4).</summary>
    public void StartMitigation(string action, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureNotClosed();
        if (string.IsNullOrWhiteSpace(action))
        {
            throw new ArgumentException("La acción de mitigación es obligatoria.", nameof(action));
        }

        if (Status is IncidentStatus.Resuelto or IncidentStatus.Cerrado)
        {
            throw new InvalidOperationException($"Transición inválida: {Status} → EnMitigacion.");
        }

        Status = IncidentStatus.EnMitigacion;
        _actions.Add(action.Trim());
        AddTimeline(actorId, occurredAtUtc, $"Mitigación iniciada: {action.Trim()}");
    }

    /// <summary>Resuelve el incidente tras mitigación verificada (Doc 14 §4.2).</summary>
    public void Resolve(string action, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureNotClosed();
        if (Status is IncidentStatus.Detectado or IncidentStatus.Resuelto)
        {
            throw new InvalidOperationException($"Transición inválida: {Status} → Resuelto.");
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            throw new ArgumentException("La acción de resolución es obligatoria.", nameof(action));
        }

        Status = IncidentStatus.Resuelto;
        ResolvedAt = occurredAtUtc;
        _actions.Add(action.Trim());
        AddTimeline(actorId, occurredAtUtc, "Incidente resuelto y verificado.");
    }

    /// <summary>
    /// Cierra el incidente con post-mortem obligatorio (Doc 14 §5.2: 400 sin
    /// post-mortem). El cierre es permanente: no hay reapertura.
    /// </summary>
    public void Close(string postMortemNotes, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        if (Status != IncidentStatus.Resuelto)
        {
            throw new InvalidOperationException($"Solo un incidente Resuelto puede cerrarse (estado actual: {Status}).");
        }

        if (string.IsNullOrWhiteSpace(postMortemNotes))
        {
            throw new ArgumentException("El post-mortem es obligatorio para cerrar (Doc 14 §5.2).", nameof(postMortemNotes));
        }

        Status = IncidentStatus.Cerrado;
        PostMortemNotes = postMortemNotes.Trim();
        ClosedAt = occurredAtUtc;
        AddTimeline(actorId, occurredAtUtc, "Incidente cerrado con post-mortem.");
    }

    /// <summary>Agrega una entrada a la cronología append-only (jamás modifica previas).</summary>
    public void AddTimelineEntry(string entry, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureNotClosed();
        if (string.IsNullOrWhiteSpace(entry))
        {
            throw new ArgumentException("La entrada de cronología es obligatoria.", nameof(entry));
        }

        AddTimeline(actorId, occurredAtUtc, entry.Trim());
    }

    /// <summary>Adjunta un documento como evidencia (Doc 14 §4.1).</summary>
    public void AttachEvidence(Guid documentId, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureNotClosed();
        if (_evidence.Contains(documentId))
        {
            throw new InvalidOperationException("La evidencia ya está adjunta al incidente.");
        }

        _evidence.Add(documentId);
        AddTimeline(actorId, occurredAtUtc, $"Evidencia adjunta ({documentId}).");
    }

    private void EnsureNotClosed()
    {
        if (Status == IncidentStatus.Cerrado)
        {
            throw new InvalidOperationException("Un incidente Cerrado es inmutable (constitution §18).");
        }
    }

    private void AddTimeline(Guid actorId, DateTimeOffset occurredAtUtc, string entry) =>
        _timeline.Add(new IncidentTimelineEntry(Guid.CreateVersion7(), occurredAtUtc, actorId, entry));
}
