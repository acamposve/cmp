using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Privacy.Application;

/// <summary>Alerta SLA de una solicitud (Doc 13 §2.3 regla 2, constitution §19.3).</summary>
public sealed record PrivacySlaAlert(
    Guid RequestId,
    Guid UserId,
    Guid? CompanyId,
    DataSubjectRequestType RequestType,
    RequestSlaPhase Phase,
    DateTimeOffset DueAtUtc);

/// <summary>
/// Job de SLA de solicitudes de titulares (Doc 13 §2.3 regla 2, constitution §19.3):
/// alerta las solicitudes próximas a vencer (75 % del plazo) y vencidas. Se ejecuta
/// desde el CMP Worker (PrivacySlaJob).
/// </summary>
public sealed partial class PrivacySlaJob(
    IDataSubjectRequestRepository requests,
    ILogger<PrivacySlaJob> logger)
{
    public async Task<IReadOnlyList<PrivacySlaAlert>> CollectAlertsAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = await requests.ListSlaAlertsAsync(now, ct);
        var alerts = new List<PrivacySlaAlert>();

        foreach (var request in candidates)
        {
            var phase = request.SlaPhase(now);
            if (phase is RequestSlaPhase.DueSoon or RequestSlaPhase.Overdue)
            {
                alerts.Add(new PrivacySlaAlert(
                    request.Id.Value,
                    request.UserId,
                    request.CompanyId,
                    request.RequestType,
                    phase,
                    request.DueAtUtc));
            }
        }

        if (alerts.Count > 0)
        {
            LogAlerts(alerts.Count);
        }

        return alerts;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "PrivacySlaJob detectó {Count} solicitudes de titulares con alerta de SLA (75 % o vencidas).")]
    private partial void LogAlerts(int count);
}
