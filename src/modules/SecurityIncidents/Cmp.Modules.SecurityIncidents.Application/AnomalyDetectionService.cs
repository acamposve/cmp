using System.Text.RegularExpressions;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.SecurityIncidents.Application;

/// <summary>
/// Puerto de contención acotada (Doc 14 §3.4, constitution §18.3): la respuesta
/// automatizada NUNCA suspende empresas ni revoca datos comerciales; solo acciones
/// de alcance estrecho (rate-limit por IP, revocar sesión/credencial, bloquear
/// endpoint). La implementación vive en el host (Identity/Integrations).
/// </summary>
public interface IContainmentPort
{
    /// <summary>Ejecuta una acción de contención acotada y confirma si se aplicó.</summary>
    Task<bool> ApplyAsync(ContainmentAction action, CancellationToken ct = default);
}

/// <summary>Tipos de contención permitidos (Doc 14 §3.4, tabla de respuesta automatizada).</summary>
public static class ContainmentActionTypes
{
    public const string RateLimitIp = "RateLimitIp";
    public const string RevokeSession = "RevokeSession";
    public const string BlockEndpoint = "BlockEndpoint";
    public const string RevokeCredential = "RevokeCredential";
    public const string BlockSession = "BlockSession";

    /// <summary>Acciones permitidas: la lista cerrada ES la invariante de contención acotada.</summary>
    public static readonly IReadOnlyList<string> Allowed =
        [RateLimitIp, RevokeSession, BlockEndpoint, RevokeCredential, BlockSession];
}

/// <summary>Acción de contención solicitada por el pipeline (Doc 14 §3.4).</summary>
public sealed record ContainmentAction(
    string ActionType,
    string TargetKey,
    Guid? CompanyId,
    Guid IncidentId,
    Guid CorrelationId);

/// <summary>
/// Pipeline de detección de anomalías (Doc 14 §3.3-3.4, constitution §18): evalúa
/// señales acumuladas por clave de actor contra umbrales configurables y, al superar
/// un umbral, abre (o deduplica) un incidente y aplica contención ACOTADA. Jamás
/// suspende empresas (invariante constitution §18.4): las acciones permitidas son
/// solo de la lista cerrada <see cref="ContainmentActionTypes.Allowed"/>.
/// </summary>
public sealed partial class AnomalyDetectionService(
    IDetectionSignalRepository signals,
    ISecurityIncidentRepository incidents,
    ISecurityNotificationPort notifications,
    IContainmentPort? containment,
    TimeProvider clock,
    ILogger<AnomalyDetectionService> logger)
{
    public const string ErrorUnknownSignalType = "SecurityIncident.UnknownSignalType";

    /// <summary>Umbral por tipo de señal (Doc 14 §3.3): ocurrencias en ventana de 10 min.</summary>
    public static readonly IReadOnlyDictionary<string, (int Threshold, IncidentSeverity Severity, string Title)> Rules =
        new Dictionary<string, (int, IncidentSeverity, string)>
        {
            ["auth.brute_force"] = (10, IncidentSeverity.High, "Fuerza bruta en autenticación"),
            ["m2m.hmac_failure"] = (5, IncidentSeverity.High, "Fallos HMAC M2M repetidos"),
            ["authz.cross_tenant_access"] = (1, IncidentSeverity.Critical, "Acceso cruzado entre empresas"),
            ["audit.bypass_rls"] = (3, IncidentSeverity.Critical, "Uso anómalo de bypass RLS"),
            ["documents.integrity_failure"] = (1, IncidentSeverity.Critical, "Corrupción de integridad documental"),
        };

    [GeneratedRegex(@"^[a-z0-9_.-]{3,80}$")]
    private static partial Regex ActorKeyRegex();

    /// <summary>Registra una señal cruda (sin PII: la clave de actor ya viene hasheada).</summary>
    public async Task RecordSignalAsync(DetectionSignal signal, CancellationToken ct = default)
    {
        if (!ActorKeyRegex().IsMatch(signal.ActorKey))
        {
            throw new InvalidOperationException("La clave de actor debe ser un hash/identificador técnico sin PII (constitution §14).");
        }

        await signals.AddAsync(signal, ct);
    }

    /// <summary>
    /// Evalúa los umbrales de detección (Doc 14 §3.3). Devuelve el número de
    /// incidentes abiertos o deduplicados en esta pasada.
    /// </summary>
    public async Task<int> EvaluateAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var opened = 0;

        foreach (var (signalType, (threshold, severity, title)) in Rules)
        {
            var offenders = await signals.ListOffendersAsync(signalType, threshold, now - EvaluationWindow, now, ct);
            foreach (var offender in offenders)
            {
                var dedupeKey = $"{signalType}:{offender.ActorKey}";
                var existing = await incidents.FindOpenByDedupeKeyAsync(dedupeKey, ct);
                if (existing is not null)
                {
                    continue; // ya hay incidente abierto para esta señal+actor
                }

                var incident = SecurityIncident.Open(
                    title,
                    severity,
                    IncidentSource.AutomatedDetection,
                    offender.CompanyId,
                    now,
                    dedupeKey);

                await incidents.AddAsync(incident, ct);
                opened++;

                LogAnomalyDetected(logger, signalType, threshold, incident.Id.Value);

                // Contención acotada (Doc 14 §3.4): solo acciones de la lista cerrada.
                if (containmentActionFor(signalType) is { } actionType && containment is not null)
                {
                    var applied = await containment.ApplyAsync(
                        new ContainmentAction(actionType, offender.ActorKey, offender.CompanyId, incident.Id.Value, Guid.CreateVersion7()), ct);
                    incident.AddTimelineEntry(
                        $"Contención acotada aplicada: {actionType} (aplicada: {applied}).",
                        Guid.Empty, now);
                    await incidents.UpdateAsync(incident, ct);
                }

                if (incident.Severity == IncidentSeverity.Critical)
                {
                    await notifications.NotifyCriticalIncidentAsync(incident, ct);
                }
            }
        }

        return opened;
    }

    /// <summary>Ventana de evaluación de umbrales (Doc 14 §3.3).</summary>
    public static TimeSpan EvaluationWindow { get; } = TimeSpan.FromMinutes(10);

    private static string? containmentActionFor(string signalType) => signalType switch
    {
        "auth.brute_force" => ContainmentActionTypes.RateLimitIp,
        "m2m.hmac_failure" => ContainmentActionTypes.RevokeCredential,
        "authz.cross_tenant_access" => ContainmentActionTypes.BlockSession,
        "audit.bypass_rls" => ContainmentActionTypes.BlockEndpoint,
        "documents.integrity_failure" => null, // sin contención automática: requiere investigación humana
        _ => null,
    };

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Anomalía detectada ({SignalType}, umbral {Threshold} superado); incidente {IncidentId} abierto con contención acotada.")]
    private static partial void LogAnomalyDetected(ILogger logger, string signalType, int threshold, Guid incidentId);
}
