using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.SecurityIncidents.Application;

/// <summary>
/// Trabajo de retención de seguridad (Doc 14 §4.4, constitution §18.1): purga las
/// señales de detección con más de 90 días y JAMÁS toca los incidentes (permanentes).
/// Cada purga se audita (categoría Security).
/// </summary>
public sealed partial class SecurityLogRetentionJob(
    IDetectionSignalRepository signals,
    IAuditRecorder audit,
    TimeProvider clock,
    ILogger<SecurityLogRetentionJob> logger)
{
    /// <summary>Retención de señales/logs de seguridad (constitution §18.1).</summary>
    public static readonly TimeSpan SignalRetention = TimeSpan.FromDays(90);

    /// <summary>
    /// Purga las señales vencidas (90d). Los incidentes NO se purgan jamás
    /// (retención permanente, constitution §18.1). Devuelve el número eliminado.
    /// </summary>
    public async Task<int> PurgeExpiredSignalsAsync(CancellationToken ct = default)
    {
        var cutoff = clock.GetUtcNow() - SignalRetention;
        var purged = await signals.PurgeOlderThanAsync(cutoff, ct);

        if (purged > 0)
        {
            LogPurged(logger, purged, cutoff);
            await audit.RecordAsync(new AuditEntryDraft(
                AuditEventCategory.Security,
                AuditEventActorType.Process,
                Guid.Empty,
                CompanyId: null,
                "security.signals.purged",
                "DetectionSignal",
                EntityId: Guid.Empty,
                BeforeState: null,
                AfterState: JsonDocument.Parse($"{{\"purged\":{purged},\"cutoffUtc\":\"{cutoff:O}\"}}"),
                new AuditEventOrigin(null, null, "cmp-worker"),
                CorrelationId: null), ct);
        }

        return purged;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Retención de seguridad: {Purged} señales de detección purgadas (corte {Cutoff:O}).")]
    private static partial void LogPurged(ILogger logger, int purged, DateTimeOffset cutoff);
}
