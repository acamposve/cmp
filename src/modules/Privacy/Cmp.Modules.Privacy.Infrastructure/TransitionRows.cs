using Cmp.Modules.Privacy.Domain;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>
/// Fila de persistencia de una transición de consentimiento (append-only, Doc 13 §2.2).
/// Separa la persistencia EF del record de dominio inmutable.
/// </summary>
public sealed class ConsentTransitionRow
{
    public Guid TransitionId { get; set; }
    public Guid ConsentId { get; set; }
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; set; }
    public string TextVersion { get; set; } = string.Empty;
    public ConsentOrigin Origin { get; set; } = new(null, null);
    public Guid? EvidenceDocumentId { get; set; }
    public string? ReasonCode { get; set; }

    public ConsentTransition ToDomain() => new(
        TransitionId, ConsentId, FromStatus, ToStatus, OccurredAtUtc, TextVersion, Origin, EvidenceDocumentId, ReasonCode);

    public static ConsentTransitionRow FromDomain(ConsentTransition transition) => new()
    {
        TransitionId = transition.TransitionId,
        ConsentId = transition.ConsentId,
        FromStatus = transition.FromStatus,
        ToStatus = transition.ToStatus,
        OccurredAtUtc = transition.OccurredAtUtc,
        TextVersion = transition.TextVersion,
        Origin = transition.Origin,
        EvidenceDocumentId = transition.EvidenceDocumentId,
        ReasonCode = transition.ReasonCode,
    };
}

/// <summary>
/// Fila de persistencia de una transición de solicitud (append-only, Doc 13 §2.3).
/// </summary>
public sealed class RequestTransitionRow
{
    public Guid TransitionId { get; set; }
    public Guid RequestId { get; set; }
    public RequestTransitionKind Kind { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public Guid? AssignedToUserId { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public string? Notes { get; set; }

    public RequestTransition ToDomain() => new(
        TransitionId, RequestId, Kind, ParseStatus(FromStatus), ParseStatus(ToStatus), AssignedToUserId, ActorId, OccurredAtUtc, Notes);

    public static RequestTransitionRow FromDomain(RequestTransition transition) => new()
    {
        TransitionId = transition.TransitionId,
        RequestId = transition.RequestId,
        Kind = transition.Kind,
        FromStatus = transition.FromStatus?.ToString(),
        ToStatus = transition.ToStatus?.ToString(),
        AssignedToUserId = transition.AssignedToUserId,
        ActorId = transition.ActorId,
        OccurredAtUtc = transition.OccurredAtUtc,
        Notes = transition.Notes,
    };

    private static DataSubjectRequestStatus? ParseStatus(string? value) =>
        value is null ? null : Enum.Parse<DataSubjectRequestStatus>(value);
}
