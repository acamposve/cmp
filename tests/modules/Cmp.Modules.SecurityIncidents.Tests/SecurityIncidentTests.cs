using Cmp.Modules.SecurityIncidents.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.SecurityIncidents.Tests;

/// <summary>
/// Pruebas del agregado SecurityIncident (Doc 14 §4.2, matriz U1-U3, U10).
/// </summary>
public class SecurityIncidentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OpenCreatesDetectadoIncidentWithTimelineEntry()
    {
        var incident = SecurityIncident.Open("Fuerza bruta detectada", IncidentSeverity.High,
            IncidentSource.AutomatedDetection, null, Now, "auth.brute_force:ip-hash");

        Assert.Equal(IncidentStatus.Detectado, incident.Status);
        Assert.Equal(IncidentSeverity.High, incident.Severity);
        Assert.Single(incident.Timeline);
        Assert.Equal("auth.brute_force:ip-hash", incident.DedupeKey);
    }

    [Fact]
    public void OpenWithoutTitleThrows()
    {
        Assert.Throws<ArgumentException>(() =>
            SecurityIncident.Open(" ", IncidentSeverity.Low, IncidentSource.ManualReport, null, Now));
    }

    [Fact]
    public void StartInvestigationWithoutAssigneeIsRejected()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Medium, IncidentSource.ManualReport, null, Now);

        var ex = Assert.Throws<InvalidOperationException>(() => incident.StartInvestigation(Guid.NewGuid(), Now));
        Assert.Contains("responsable", ex.Message);
    }

    [Fact]
    public void FullLifecycleDetectadoToCerradoSucceeds()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Medium, IncidentSource.ManualReport, null, Now);
        var actor = Guid.NewGuid();

        incident.AssignTo(actor, Now);
        incident.StartInvestigation(actor, Now);
        incident.StartMitigation("Rate-limit por IP", actor, Now);
        incident.Resolve("Acceso bloqueado y verificado", actor, Now);
        incident.Close("Post-mortem: credencial comprometida rotada.", actor, Now);

        Assert.Equal(IncidentStatus.Cerrado, incident.Status);
        Assert.NotNull(incident.ResolvedAt);
        Assert.NotNull(incident.ClosedAt);
        Assert.Equal(6, incident.Timeline.Count);
    }

    [Fact]
    public void CloseWithoutPostMortemIsRejected()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Low, IncidentSource.ManualReport, null, Now);
        incident.AssignTo(Guid.NewGuid(), Now);
        incident.StartInvestigation(Guid.NewGuid(), Now);
        incident.Resolve("Acción", Guid.NewGuid(), Now);

        Assert.Throws<ArgumentException>(() => incident.Close(" ", Guid.NewGuid(), Now));
    }

    [Fact]
    public void ClosedIncidentIsImmutable()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Low, IncidentSource.ManualReport, null, Now);
        incident.AssignTo(Guid.NewGuid(), Now);
        incident.StartInvestigation(Guid.NewGuid(), Now);
        incident.StartMitigation("Acción", Guid.NewGuid(), Now);
        incident.Resolve("Acción", Guid.NewGuid(), Now);
        incident.Close("Post-mortem", Guid.NewGuid(), Now);

        Assert.Throws<InvalidOperationException>(() => incident.AddTimelineEntry("nueva", Guid.NewGuid(), Now));
        Assert.Throws<InvalidOperationException>(() => incident.AssignTo(Guid.NewGuid(), Now));
    }

    [Fact]
    public void InvestigationWithoutAssigneeIsRejected()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Medium, IncidentSource.ManualReport, null, Now);

        Assert.Throws<InvalidOperationException>(() => incident.StartInvestigation(Guid.NewGuid(), Now));
    }

    [Fact]
    public void AttachEvidenceDuplicatedIsRejected()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Low, IncidentSource.ManualReport, null, Now);
        var documentId = Guid.NewGuid();

        incident.AttachEvidence(documentId, Guid.NewGuid(), Now);

        Assert.Throws<InvalidOperationException>(() => incident.AttachEvidence(documentId, Guid.NewGuid(), Now));
    }

    [Fact]
    public void TimelineIsAppendOnly()
    {
        var incident = SecurityIncident.Open("Título", IncidentSeverity.Low, IncidentSource.ManualReport, null, Now);
        var original = incident.Timeline.ToList();

        incident.AddTimelineEntry("Nueva entrada", Guid.NewGuid(), Now);

        Assert.Equal(2, incident.Timeline.Count);
        Assert.Equal(original[0], incident.Timeline[0]); // la entrada original permanece intacta
    }
}
