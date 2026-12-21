using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Privacy.Domain;

/// <summary>Identificador fuerte de solicitud de titular (UUID v7, Doc 13 §2.3).</summary>
public sealed record DataSubjectRequestId
{
    public Guid Value { get; }

    private DataSubjectRequestId(Guid value)
    {
        Value = value;
    }

    public static DataSubjectRequestId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de solicitud no puede ser vacío.", nameof(value));
        }

        return new DataSubjectRequestId(value);
    }

    public override string ToString() => Value.ToString();
}

/// <summary>Tipo de solicitud de derechos del titular (Doc 13 §2.3, constitution §16.1).</summary>
public enum DataSubjectRequestType
{
    /// <summary>Acceso: qué datos se tratan y con qué finalidad.</summary>
    Access,

    /// <summary>Rectificación de datos inexactos.</summary>
    Rectification,

    /// <summary>Eliminación (derecho al olvido → Crypto-Shredding).</summary>
    Erasure,

    /// <summary>Anonimización por referencia (constitution §14).</summary>
    Anonymization,

    /// <summary>Revocación de consentimiento(s).</summary>
    ConsentRevocation,
}

/// <summary>Ciclo de vida de la solicitud (Doc 13 §2.3, constitution §16.1).</summary>
public enum DataSubjectRequestStatus
{
    Submitted,
    InReview,
    PendingApproval,
    Completed,
    Rejected,
}

/// <summary>
/// Solicitud de ejercicio de derechos del titular (Doc 13 §2.3, constitution §16.1):
/// estados, responsable, fechas e historial append-only.
/// </summary>
public sealed class DataSubjectRequest : AggregateRoot<DataSubjectRequestId>
{
    /// <summary>Titular de la solicitud (UUID v7, sin PII).</summary>
    public Guid UserId { get; private set; }

    /// <summary>Empresa vinculada; null para solicitudes de plataforma (Doc 13 §2.2).</summary>
    public Guid? CompanyId { get; private set; }

    public DataSubjectRequestType RequestType { get; private set; }

    public DataSubjectRequestStatus Status { get; private set; }

    /// <summary>Responsable asignado (Privacy Admin / Company Admin).</summary>
    public Guid? AssignedToUserId { get; private set; }

    /// <summary>Fecha de presentación (UTC, constitution §23.5).</summary>
    public DateTimeOffset SubmittedAtUtc { get; private set; }

    /// <summary>Plazo legal configurable (constitution §25.5; por defecto 30 días, GDPR art. 12.3).</summary>
    public DateTimeOffset DueAtUtc { get; private set; }

    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    /// <summary>Notas de resolución SIN PII (sanitizadas, constitution §14 y Doc 11 §3.1).</summary>
    public string? ResolutionNotes { get; private set; }

    /// <summary>Historial append-only: estados, responsables, fechas (constitution §16.1).</summary>
    public IReadOnlyList<RequestTransition> History => _history;

    private readonly List<RequestTransition> _history = [];

    private DataSubjectRequest(DataSubjectRequestId id) : base(id)
    {
    }

    /// <summary>
    /// Rehidratación desde persistencia (Doc 01 §5.2): reconstruye la solicitud con
    /// su historial append-only completo. Solo el repositorio de Infrastructure
    /// puede invocarlo; el estado reconstruido es idéntico al persistido.
    /// </summary>
    internal static DataSubjectRequest Rehydrate(
        DataSubjectRequestId id,
        Guid userId,
        Guid? companyId,
        DataSubjectRequestType requestType,
        DataSubjectRequestStatus status,
        Guid? assignedToUserId,
        DateTimeOffset submittedAtUtc,
        DateTimeOffset dueAtUtc,
        DateTimeOffset? resolvedAtUtc,
        string? resolutionNotes,
        IReadOnlyList<RequestTransition> history)
    {
        var request = new DataSubjectRequest(id)
        {
            UserId = userId,
            CompanyId = companyId,
            RequestType = requestType,
            Status = status,
            AssignedToUserId = assignedToUserId,
            SubmittedAtUtc = submittedAtUtc,
            DueAtUtc = dueAtUtc,
            ResolvedAtUtc = resolvedAtUtc,
            ResolutionNotes = resolutionNotes,
        };
        ((List<RequestTransition>)request._history).AddRange(history);
        return request;
    }

    /// <summary>
    /// Carga el historial persistido en la instancia materializada (y rastreada) por
    /// EF: así las transiciones posteriores (asignar, revisar, completar, rechazar)
    /// quedan en el ChangeTracker y se sincronizan en SaveChanges. Solo Infrastructure.
    /// </summary>
    internal void LoadHistory(IEnumerable<RequestTransition> history)
    {
        _history.Clear();
        _history.AddRange(history);
    }

    /// <summary>Presentación de la solicitud (autoservicio o administrador, Doc 13 §2.3).</summary>
    public static DataSubjectRequest Submit(
        Guid userId,
        Guid? companyId,
        DataSubjectRequestType requestType,
        DateTimeOffset dueAtUtc,
        DateTimeOffset submittedAtUtc)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("El titular de la solicitud es obligatorio.", nameof(userId));
        }

        if (dueAtUtc <= submittedAtUtc)
        {
            throw new ArgumentException("El plazo legal debe ser posterior a la presentación.", nameof(dueAtUtc));
        }

        var request = new DataSubjectRequest(DataSubjectRequestId.From(Guid.CreateVersion7()))
        {
            UserId = userId,
            CompanyId = companyId,
            RequestType = requestType,
            Status = DataSubjectRequestStatus.Submitted,
            SubmittedAtUtc = submittedAtUtc,
            DueAtUtc = dueAtUtc,
        };

        request._history.Add(RequestTransition.Submitted(request.Id.Value, submittedAtUtc));
        return request;
    }

    /// <summary>Asignación de responsable interno (Doc 13 §3.1 nivel 2).</summary>
    public void AssignTo(Guid assignedToUserId, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureOpen("asignar");
        if (assignedToUserId == Guid.Empty)
        {
            throw new ArgumentException("El responsable asignado es obligatorio.", nameof(assignedToUserId));
        }

        AssignedToUserId = assignedToUserId;
        _history.Add(RequestTransition.Assigned(Id.Value, assignedToUserId, actorId, occurredAtUtc));
    }

    /// <summary>Submitted → InReview (Doc 13 §2.3 regla 1).</summary>
    public void StartReview(Guid actorId, DateTimeOffset occurredAtUtc)
    {
        EnsureStatus(DataSubjectRequestStatus.Submitted, "iniciar revisión");
        Status = DataSubjectRequestStatus.InReview;
        _history.Add(RequestTransition.StatusChange(
            Id.Value, DataSubjectRequestStatus.InReview, actorId, occurredAtUtc));
    }

    /// <summary>Bloqueo legal o doble control (Doc 13 §4.2): PendingApproval con motivo sin PII.</summary>
    public void MarkPendingApproval(string reason, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        if (Status is not (DataSubjectRequestStatus.Submitted or DataSubjectRequestStatus.InReview))
        {
            throw new InvalidOperationException(
                $"Solo una solicitud Submitted/InReview puede pasar a PendingApproval (estado actual: {Status}).");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("El motivo del bloqueo legal es obligatorio (sin PII).", nameof(reason));
        }

        Status = DataSubjectRequestStatus.PendingApproval;
        ResolutionNotes = reason.Trim();
        _history.Add(RequestTransition.PendingApproval(Id.Value, reason.Trim(), actorId, occurredAtUtc));
    }

    /// <summary>Resolución positiva (Doc 13 §2.3): notes sin PII, sanitizadas aguas arriba.</summary>
    public void Complete(string resolutionNotes, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        if (Status is DataSubjectRequestStatus.Completed or DataSubjectRequestStatus.Rejected)
        {
            throw new InvalidOperationException(
                $"La solicitud {Id.Value} ya está resuelta ({Status}); no puede completarse de nuevo.");
        }

        if (string.IsNullOrWhiteSpace(resolutionNotes))
        {
            throw new ArgumentException("Las notas de resolución son obligatorias (sin PII).", nameof(resolutionNotes));
        }

        Status = DataSubjectRequestStatus.Completed;
        ResolvedAtUtc = occurredAtUtc;
        ResolutionNotes = resolutionNotes.Trim();
        _history.Add(RequestTransition.Completed(Id.Value, resolutionNotes.Trim(), actorId, occurredAtUtc));
    }

    /// <summary>Rechazo con motivo obligatorio (Doc 13 §5.2: 400 sin motivo).</summary>
    public void Reject(string resolutionNotes, Guid actorId, DateTimeOffset occurredAtUtc)
    {
        if (Status is DataSubjectRequestStatus.Completed or DataSubjectRequestStatus.Rejected)
        {
            throw new InvalidOperationException(
                $"La solicitud {Id.Value} ya está resuelta ({Status}); no puede rechazarse de nuevo.");
        }

        if (string.IsNullOrWhiteSpace(resolutionNotes))
        {
            throw new ArgumentException("El motivo del rechazo es obligatorio (sin PII).", nameof(resolutionNotes));
        }

        Status = DataSubjectRequestStatus.Rejected;
        ResolvedAtUtc = occurredAtUtc;
        ResolutionNotes = resolutionNotes.Trim();
        _history.Add(RequestTransition.Rejected(Id.Value, resolutionNotes.Trim(), actorId, occurredAtUtc));
    }

    /// <summary>Semáforo SLA (Doc 13 §2.3 regla 2): en plazo / próximo a vencer (75 %) / vencida.</summary>
    public RequestSlaPhase SlaPhase(DateTimeOffset nowUtc)
    {
        if (Status is DataSubjectRequestStatus.Completed or DataSubjectRequestStatus.Rejected)
        {
            return RequestSlaPhase.Resolved;
        }

        if (nowUtc >= DueAtUtc)
        {
            return RequestSlaPhase.Overdue;
        }

        var total = DueAtUtc - SubmittedAtUtc;
        var elapsed = nowUtc - SubmittedAtUtc;
        return elapsed >= total * 0.75 ? RequestSlaPhase.DueSoon : RequestSlaPhase.OnTrack;
    }

    private void EnsureOpen(string operation)
    {
        if (Status is DataSubjectRequestStatus.Completed or DataSubjectRequestStatus.Rejected)
        {
            throw new InvalidOperationException(
                $"No se puede {operation} una solicitud ya resuelta ({Status}).");
        }
    }

    private void EnsureStatus(DataSubjectRequestStatus expected, string operation)
    {
        if (Status != expected)
        {
            throw new InvalidOperationException(
                $"Para {operation} la solicitud debe estar en estado {expected} (actual: {Status}).");
        }
    }
}

/// <summary>Tipos de transición del historial de solicitudes (Doc 13 §2.3).</summary>
public enum RequestTransitionKind
{
    Submitted,
    Assigned,
    StatusChanged,
    PendingApproval,
    Completed,
    Rejected,
}

/// <summary>
/// Transición histórica inmutable de la solicitud (append-only, constitution §16.1):
/// cada cambio de estado, responsable o fecha se agrega, nunca se reescribe.
/// </summary>
public sealed record RequestTransition(
    Guid TransitionId,
    Guid RequestId,
    RequestTransitionKind Kind,
    DataSubjectRequestStatus? FromStatus,
    DataSubjectRequestStatus? ToStatus,
    Guid? AssignedToUserId,
    Guid ActorId,
    DateTimeOffset OccurredAtUtc,
    string? Notes)
{
    internal static RequestTransition Submitted(Guid requestId, DateTimeOffset occurredAtUtc) => new(
        Guid.CreateVersion7(), requestId, RequestTransitionKind.Submitted,
        null, DataSubjectRequestStatus.Submitted, null, Guid.Empty, occurredAtUtc, null);

    internal static RequestTransition Assigned(
        Guid requestId, Guid assignedToUserId, Guid actorId, DateTimeOffset occurredAtUtc) => new(
        Guid.CreateVersion7(), requestId, RequestTransitionKind.Assigned,
        null, null, assignedToUserId, actorId, occurredAtUtc, null);

    internal static RequestTransition StatusChange(
        Guid requestId, DataSubjectRequestStatus toStatus, Guid actorId, DateTimeOffset occurredAtUtc) => new(
        Guid.CreateVersion7(), requestId, RequestTransitionKind.StatusChanged,
        null, toStatus, null, actorId, occurredAtUtc, null);

    internal static RequestTransition PendingApproval(
        Guid requestId, string reason, Guid actorId, DateTimeOffset occurredAtUtc) => new(
        Guid.CreateVersion7(), requestId, RequestTransitionKind.PendingApproval,
        null, DataSubjectRequestStatus.PendingApproval, null, actorId, occurredAtUtc, reason);

    internal static RequestTransition Completed(
        Guid requestId, string notes, Guid actorId, DateTimeOffset occurredAtUtc) => new(
        Guid.CreateVersion7(), requestId, RequestTransitionKind.Completed,
        null, DataSubjectRequestStatus.Completed, null, actorId, occurredAtUtc, notes);

    internal static RequestTransition Rejected(
        Guid requestId, string notes, Guid actorId, DateTimeOffset occurredAtUtc) => new(
        Guid.CreateVersion7(), requestId, RequestTransitionKind.Rejected,
        null, DataSubjectRequestStatus.Rejected, null, actorId, occurredAtUtc, notes);
}

/// <summary>Fase de SLA de una solicitud (Doc 13 §2.3 regla 2, constitution §19.3).</summary>
public enum RequestSlaPhase
{
    /// <summary>En plazo (menos del 75 % del plazo consumido).</summary>
    OnTrack,

    /// <summary>Próxima a vencer (75 % del plazo o más).</summary>
    DueSoon,

    /// <summary>Vencida.</summary>
    Overdue,

    /// <summary>Ya resuelta (sin semáforo).</summary>
    Resolved,
}
