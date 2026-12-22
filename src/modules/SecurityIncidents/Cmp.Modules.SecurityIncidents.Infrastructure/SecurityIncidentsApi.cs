using Cmp.Modules.SecurityIncidents.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using Cmp.Modules.SecurityIncidents.PublicApi;

namespace Cmp.Modules.SecurityIncidents.Infrastructure;

/// <summary>
/// Adaptador del contrato público (Doc 14 §5.1): otros módulos abren incidentes
/// (verificación de cadena de auditoría, integridad documental) sin acoplarse a
/// las capas internas del módulo.
/// </summary>
public sealed class SecurityIncidentsApi(
    SecurityIncidentService service,
    AnomalyDetectionService detection,
    TimeProvider clock) : ISecurityIncidentsApi
{
    public async Task<Guid> OpenAsync(SecurityIncidentDraft draft, CancellationToken ct = default)
    {
        var incident = await service.OpenAsync(new OpenIncidentCommand(
            draft.Title,
            draft.Severity.ToString(),
            draft.Source.ToString(),
            draft.AffectedCompanyId,
            draft.DedupeKey,
            ActorId: Guid.Empty,
            OccurredAtUtc: clock.GetUtcNow()), ct);
        return incident.Id.Value;
    }

    public Task RecordSignalAsync(SecuritySignalDraft signal, CancellationToken ct = default) =>
        detection.RecordSignalAsync(new DetectionSignal(
            signal.SignalType, signal.ActorKey, signal.CompanyId, signal.UserId, signal.OccurredAt, signal.CorrelationId), ct);
}
