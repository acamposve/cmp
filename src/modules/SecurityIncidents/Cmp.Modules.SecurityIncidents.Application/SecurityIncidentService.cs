using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.SecurityIncidents.Domain;

namespace Cmp.Modules.SecurityIncidents.Application;

/// <summary>
/// Puerto de notificación de incidentes críticos (Doc 14 §4.2 regla 2): un incidente
/// Critical notifica SIEMPRE a los CMP Admin. La implementación real (Outbox →
/// Notifications, Doc 15 §5) llega con W4-T4; el host registra un adaptador.
/// </summary>
public interface ISecurityNotificationPort
{
    Task NotifyCriticalIncidentAsync(SecurityIncident incident, CancellationToken ct = default);
}

/// <summary>Comando de apertura de incidente (detección automática o manual, Doc 14 §5.1).</summary>
public sealed record OpenIncidentCommand(
    string Title,
    string Severity,
    string Source,
    Guid? AffectedCompanyId,
    string? DedupeKey,
    Guid ActorId,
    DateTimeOffset OccurredAtUtc);

/// <summary>Comando de transición de ciclo de vida (Doc 14 §4.2).</summary>
public sealed record IncidentTransitionCommand(
    string Operation,
    Guid IncidentId,
    Guid ActorId,
    DateTimeOffset OccurredAtUtc,
    string? Action = null,
    string? PostMortemNotes = null,
    string? TimelineEntry = null,
    Guid? EvidenceDocumentId = null,
    Guid? AssignToUserId = null);

/// <summary>Filtros de consulta (Doc 14 §5.2).</summary>
public sealed record IncidentQuery(IncidentStatus? Status, IncidentSeverity? Severity, Guid? AffectedCompanyId, int Limit);

/// <summary>
/// Casos de uso del agregado SecurityIncident (Doc 14 §4-5): apertura con
/// deduplicación, ciclo de vida, cronología append-only y evidencias. Cada
/// operación audita (categoría Security, Doc 11 §2.1) y sanitiza el texto
/// fail-closed (constitution §14 y §17.1).
/// </summary>
public sealed class SecurityIncidentService(
    ISecurityIncidentRepository incidents,
    IAuditRecorder audit,
    ISecurityNotificationPort notifications)
{
    public const string ErrorNotFound = "SecurityIncident.NotFound";
    public const string ErrorAlreadyClosed = "SecurityIncident.AlreadyClosed";
    public const string ErrorInvalidTransition = "SecurityIncident.InvalidTransition";
    public const string ErrorAssigneeRequired = "SecurityIncident.AssigneeRequired";
    public const string ErrorPostMortemRequired = "SecurityIncident.PostMortemRequired";
    public const string ErrorTextRejected = "SecurityIncident.TextRejected";
    public const string ErrorEvidenceDuplicated = "SecurityIncident.EvidenceAlreadyAttached";

    /// <summary>
    /// Abre un incidente (Doc 14 §5.1 regla 1): si existe otro ABIERTO con la misma
    /// clave de deduplicación, NO se duplica — se agrega una entrada de cronología
    /// al incidente existente y se devuelve su identificador.
    /// </summary>
    public async Task<SecurityIncident> OpenAsync(OpenIncidentCommand command, CancellationToken ct = default)
    {
        var title = SanitizeOrThrow(command.Title, "El título");
        var dedupeKey = string.IsNullOrWhiteSpace(command.DedupeKey) ? null : command.DedupeKey.Trim();

        if (dedupeKey is not null)
        {
            var existing = await incidents.FindOpenByDedupeKeyAsync(dedupeKey, ct);
            if (existing is not null)
            {
                existing.AddTimelineEntry(
                    $"Señal recurrente deduplicada ({command.Source}; {command.DedupeKey}).",
                    command.ActorId, command.OccurredAtUtc);
                await incidents.UpdateAsync(existing, ct);
                return existing;
            }
        }

        var incident = SecurityIncident.Open(
            title,
            ParseSeverity(command.Severity),
            ParseSource(command.Source),
            command.AffectedCompanyId,
            command.OccurredAtUtc,
            dedupeKey);

        await incidents.AddAsync(incident, ct);
        await AuditAsync(incident, "security.incident.opened", command.ActorId, command.OccurredAtUtc, ct);

        if (incident.Severity == IncidentSeverity.Critical)
        {
            await notifications.NotifyCriticalIncidentAsync(incident, ct);
        }

        return incident;
    }

    /// <summary>Ejecuta una transición de ciclo de vida (Doc 14 §4.2).</summary>
    public async Task<SecurityIncident> TransitionAsync(IncidentTransitionCommand command, CancellationToken ct = default)
    {
        var incident = await incidents.GetByIdAsync(SecurityIncidentId.From(command.IncidentId), ct)
            ?? throw new InvalidOperationException(ErrorNotFound);

        try
        {
            switch (command.Operation)
            {
                case "assign":
                    incident.AssignTo(command.AssignToUserId
                        ?? throw new InvalidOperationException(ErrorAssigneeRequired), command.OccurredAtUtc);
                    break;
                case "start-investigation":
                    incident.StartInvestigation(command.ActorId, command.OccurredAtUtc);
                    break;
                case "start-mitigation":
                    incident.StartMitigation(SanitizeOrThrow(command.Action, "La acción"), command.ActorId, command.OccurredAtUtc);
                    break;
                case "resolve":
                    incident.Resolve(SanitizeOrThrow(command.Action, "La acción"), command.ActorId, command.OccurredAtUtc);
                    break;
                case "close":
                    incident.Close(SanitizeOrThrow(command.PostMortemNotes, "El post-mortem"), command.ActorId, command.OccurredAtUtc);
                    break;
                case "add-timeline-entry":
                    incident.AddTimelineEntry(SanitizeOrThrow(command.TimelineEntry, "La entrada"), command.ActorId, command.OccurredAtUtc);
                    break;
                case "attach-evidence":
                    incident.AttachEvidence(command.EvidenceDocumentId
                        ?? throw new InvalidOperationException("El documento de evidencia es obligatorio."),
                        command.ActorId, command.OccurredAtUtc);
                    break;
                default:
                    throw new InvalidOperationException(ErrorInvalidTransition);
            }
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(ErrorTextRejected, ex);
        }
        catch (IncidentTextSanitizer.SanitizationException ex)
        {
            throw new InvalidOperationException(ErrorTextRejected, ex);
        }
        catch (InvalidOperationException ex) when (ex.Message == "Un incidente Cerrado es inmutable (constitution §18).")
        {
            throw new InvalidOperationException(ErrorAlreadyClosed, ex);
        }

        await incidents.UpdateAsync(incident, ct);
        await AuditAsync(incident, $"security.incident.{command.Operation}", command.ActorId, command.OccurredAtUtc, ct);
        return incident;
    }

    public Task<SecurityIncident?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        incidents.GetByIdAsync(SecurityIncidentId.From(id), ct);

    public Task<IReadOnlyList<SecurityIncident>> ListAsync(IncidentQuery query, CancellationToken ct = default) =>
        incidents.ListAsync(new IncidentListFilter(query.Status, query.Severity, query.AffectedCompanyId, query.Limit), ct);

    private static IncidentSeverity ParseSeverity(string severity)
    {
        if (!Enum.TryParse<IncidentSeverity>(severity, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
        {
            throw new InvalidOperationException($"Severidad inválida: {severity}.");
        }

        return parsed;
    }

    private static IncidentSource ParseSource(string source)
    {
        if (!Enum.TryParse<IncidentSource>(source, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
        {
            throw new InvalidOperationException($"Origen inválido: {source}.");
        }

        return parsed;
    }

    private static string SanitizeOrThrow(string? text, string label)
    {
        try
        {
            return IncidentTextSanitizer.Sanitize(text, label);
        }
        catch (IncidentTextSanitizer.SanitizationException ex)
        {
            throw new InvalidOperationException(ErrorTextRejected, ex);
        }
    }

    private async Task AuditAsync(SecurityIncident incident, string operation, Guid actorId, DateTimeOffset occurredAtUtc, CancellationToken ct)
    {
        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Security,
            AuditEventActorType.User,
            actorId,
            incident.AffectedCompanyId,
            operation,
            "SecurityIncident",
            incident.Id.Value,
            BeforeState: null,
            AfterState: JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                incident.Status,
                Severity = incident.Severity.ToString(),
                Source = incident.Source.ToString(),
            })),
            new AuditEventOrigin(null, null, "cmp-api"),
            null), ct);
    }
}
