using Cmp.Modules.Privacy.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Privacy.Tests;

/// <summary>Pruebas del agregado DataSubjectRequest (Doc 13 §2.3, matriz U5–U6).</summary>
public sealed class DataSubjectRequestTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Submitted = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static DataSubjectRequest NewRequest() =>
        DataSubjectRequest.Submit(UserId, CompanyId, DataSubjectRequestType.Erasure, Submitted.AddDays(30), Submitted);

    // U5: ciclo de vida con historial completo.
    [Fact]
    public void LifecycleRecordsFullHistory()
    {
        var request = NewRequest();

        request.AssignTo(ActorId, ActorId, Submitted.AddHours(1));
        request.StartReview(ActorId, Submitted.AddHours(2));
        request.Complete("Resuelta: datos eliminados por referencia.", ActorId, Submitted.AddDays(3));

        request.Status.ShouldBe(DataSubjectRequestStatus.Completed);
        request.ResolvedAtUtc.ShouldBe(Submitted.AddDays(3));
        request.AssignedToUserId.ShouldBe(ActorId);
        request.History.Count.ShouldBe(4); // Submitted, Assigned, StatusChanged, Completed
        request.History.Select(t => t.Kind).ShouldBe(new[]
        {
            RequestTransitionKind.Submitted,
            RequestTransitionKind.Assigned,
            RequestTransitionKind.StatusChanged,
            RequestTransitionKind.Completed,
        });
    }

    // U5: rechazo con motivo obligatorio.
    [Fact]
    public void RejectRequiresNotes()
    {
        var request = NewRequest();

        Should.Throw<ArgumentException>(() => request.Reject("  ", ActorId, Submitted.AddDays(1)));
    }

    // U5: transiciones inválidas fallan.
    [Fact]
    public void InvalidTransitionsThrow()
    {
        var request = NewRequest();

        // StartReview exige Submitted; tras completar no se puede re-abrir.
        request.StartReview(ActorId, Submitted.AddHours(1));
        request.Complete("Resuelta.", ActorId, Submitted.AddDays(1));

        Should.Throw<InvalidOperationException>(() => request.StartReview(ActorId, Submitted.AddDays(2)));
        Should.Throw<InvalidOperationException>(() => request.Reject("motivo", ActorId, Submitted.AddDays(2)));
    }

    // U6: DueAt configurable y semáforo SLA (75 % / vencida).
    [Fact]
    public void SlaPhaseFlagsDueSoonAndOverdue()
    {
        var request = NewRequest(); // 30 días de plazo

        // < 75 % del plazo: en plazo.
        request.SlaPhase(Submitted.AddDays(10)).ShouldBe(RequestSlaPhase.OnTrack);

        // ≥ 75 % del plazo (22.5 días): próxima a vencer.
        request.SlaPhase(Submitted.AddDays(23)).ShouldBe(RequestSlaPhase.DueSoon);

        // Vencida.
        request.SlaPhase(Submitted.AddDays(31)).ShouldBe(RequestSlaPhase.Overdue);

        // Resuelta: sin semáforo.
        request.Complete("Resuelta.", ActorId, Submitted.AddDays(2));
        request.SlaPhase(Submitted.AddDays(40)).ShouldBe(RequestSlaPhase.Resolved);
    }

    // PendingApproval con motivo (bloqueo legal, Doc 13 §4.2).
    [Fact]
    public void MarkPendingApprovalRecordsReason()
    {
        var request = NewRequest();
        request.StartReview(ActorId, Submitted.AddHours(1));

        request.MarkPendingApproval("Obligación fiscal vigente hasta 2027-03-31.", ActorId, Submitted.AddDays(2));

        request.Status.ShouldBe(DataSubjectRequestStatus.PendingApproval);
        request.ResolutionNotes.ShouldBe("Obligación fiscal vigente hasta 2027-03-31.");
        request.History[^1].Kind.ShouldBe(RequestTransitionKind.PendingApproval);
    }

    // Validaciones de construcción.
    [Fact]
    public void SubmitValidatesArguments()
    {
        Should.Throw<ArgumentException>(() =>
            DataSubjectRequest.Submit(Guid.Empty, CompanyId, DataSubjectRequestType.Access, Submitted.AddDays(30), Submitted));

        Should.Throw<ArgumentException>(() =>
            DataSubjectRequest.Submit(UserId, CompanyId, DataSubjectRequestType.Access, Submitted, Submitted));
    }
}
