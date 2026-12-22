using Cmp.BuildingBlocks.Application;
using Cmp.Modules.SecurityIncidents.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.SecurityIncidents.Infrastructure;

/// <summary>
/// Endpoints REST del módulo SecurityIncidents (Doc 14 §5.2): gestión exclusiva de
/// CMP Admin (IsPlatformAdmin, Doc 03 §4.2). Errores RFC 9457 con X-Correlation-Id.
/// </summary>
public static class SecurityIncidentEndpoints
{
    public static IEndpointRouteBuilder MapSecurityIncidentEndpoints(this IEndpointRouteBuilder app)
    {
        var incidents = app.MapGroup("/api/v1/security-incidents")
            .WithTags("SecurityIncidents");

        incidents.MapGet("/", ListAsync).RequireAuthorization();
        incidents.MapGet("/{id}", GetAsync).RequireAuthorization();
        incidents.MapPost("/", OpenAsync).RequireAuthorization();
        incidents.MapPost("/{id}/assign", AssignAsync).RequireAuthorization();
        incidents.MapPost("/{id}/start-investigation", StartInvestigationAsync).RequireAuthorization();
        incidents.MapPost("/{id}/start-mitigation", StartMitigationAsync).RequireAuthorization();
        incidents.MapPost("/{id}/resolve", ResolveAsync).RequireAuthorization();
        incidents.MapPost("/{id}/close", CloseAsync).RequireAuthorization();
        incidents.MapPost("/{id}/timeline", AddTimelineEntryAsync).RequireAuthorization();
        incidents.MapPost("/{id}/evidence", AttachEvidenceAsync).RequireAuthorization();

        return app;
    }

    private static ProblemHttpResult Problem403() =>
        TypedResults.Problem(statusCode: 403, title: "Forbidden",
            detail: "Solo el administrador de plataforma gestiona incidentes de seguridad (Doc 14 §5.2).",
            type: "https://cmp.example.com/errors/security-incidents/only-platform-admin");

    private static bool IsPlatformAdmin(ITenantContextAccessor tenantAccessor) => tenantAccessor.Current.IsPlatformAdmin;

    private static async Task<IResult> ListAsync(
        [AsParameters] IncidentListRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var incidents = await service.ListAsync(new IncidentQuery(
            ParseStatus(request.Status),
            ParseSeverity(request.Severity),
            request.CompanyId,
            Math.Clamp(request.Limit, 1, 200)), ct);

        return TypedResults.Ok(incidents.Select(ToResponse).ToList());
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var incident = await service.GetByIdAsync(id);
        return incident is null
            ? TypedResults.Problem(Problem404(id))
            : Results.Ok(ToResponse(incident));
    }

    private static async Task<IResult> OpenAsync(
        OpenIncidentRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        try
        {
            var incident = await service.OpenAsync(new OpenIncidentCommand(
                request.Title,
                request.Severity,
                request.Source,
                request.AffectedCompanyId,
                request.DedupeKey,
                tenantAccessor.Current.UserId ?? Guid.Empty,
                DateTimeOffset.UtcNow), ct);
            return TypedResults.Created($"/api/v1/security-incidents/{incident.Id.Value}", ToResponse(incident));
        }
        catch (InvalidOperationException ex) when (ex.Message == SecurityIncidentService.ErrorTextRejected)
        {
            return TypedResults.Problem(statusCode: 400, title: "Texto rechazado",
                detail: "El texto contiene PII o datos restringidos (constitution §14 y §17.1).",
                type: "https://cmp.example.com/errors/security-incidents/text-rejected");
        }
    }

    private static async Task<IResult> AssignAsync(
        Guid id,
        AssignIncidentRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct) =>
        await TransitionAsync("assign", id, new IncidentTransitionCommand(
            "assign", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow, AssignToUserId: request.UserId), service, tenantAccessor, ct);

    private static async Task<IResult> StartInvestigationAsync(
        Guid id, SecurityIncidentService service, ITenantContextAccessor tenantAccessor, CancellationToken ct) =>
        await TransitionAsync("start-investigation", id, new IncidentTransitionCommand(
            "start-investigation", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow), service, tenantAccessor, ct);

    private static async Task<IResult> StartMitigationAsync(
        Guid id,
        IncidentActionRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct) =>
        await TransitionAsync("start-mitigation", id, new IncidentTransitionCommand(
            "start-mitigation", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow, Action: request.Action), service, tenantAccessor, ct);

    private static async Task<IResult> ResolveAsync(
        Guid id,
        IncidentActionRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct) =>
        await TransitionAsync("resolve", id, new IncidentTransitionCommand(
            "resolve", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow, Action: request.Action), service, tenantAccessor, ct);

    private static async Task<IResult> CloseAsync(
        Guid id,
        CloseIncidentRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct) =>
        await TransitionAsync("close", id, new IncidentTransitionCommand(
            "close", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow, PostMortemNotes: request.PostMortemNotes), service, tenantAccessor, ct);

    private static async Task<IResult> AddTimelineEntryAsync(
        Guid id,
        AddTimelineEntryRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct) =>
        await TransitionAsync("add-timeline-entry", id, new IncidentTransitionCommand(
            "add-timeline-entry", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow, TimelineEntry: request.Entry), service, tenantAccessor, ct);

    private static async Task<IResult> AttachEvidenceAsync(
        Guid id,
        AttachEvidenceRequest request,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct) =>
        await TransitionAsync("attach-evidence", id, new IncidentTransitionCommand(
            "attach-evidence", id, tenantAccessor.Current.UserId ?? Guid.Empty, DateTimeOffset.UtcNow, EvidenceDocumentId: request.DocumentId), service, tenantAccessor, ct);

    private static async Task<IResult> TransitionAsync(
        string operation,
        Guid id,
        IncidentTransitionCommand command,
        SecurityIncidentService service,
        ITenantContextAccessor tenantAccessor,
        CancellationToken ct)
    {
        if (!tenantAccessor.Current.IsPlatformAdmin)
        {
            return Problem403();
        }

        try
        {
            var incident = await service.TransitionAsync(command, ct);
            return TypedResults.Ok(ToResponse(incident));
        }
        catch (InvalidOperationException ex) when (ex.Message == SecurityIncidentService.ErrorNotFound)
        {
            return TypedResults.Problem(Problem404(id));
        }
        catch (InvalidOperationException ex) when (ex.Message == SecurityIncidentService.ErrorAlreadyClosed)
        {
            return TypedResults.Problem(statusCode: 409, title: "Incidente cerrado",
                detail: "Un incidente Cerrado es inmutable (constitution §18).",
                type: "https://cmp.example.com/errors/security-incidents/already-closed");
        }
        catch (InvalidOperationException ex) when (
            ex.Message == SecurityIncidentService.ErrorInvalidTransition ||
            ex.Message == SecurityIncidentService.ErrorAssigneeRequired ||
            ex.Message == SecurityIncidentService.ErrorPostMortemRequired ||
            ex.Message == SecurityIncidentService.ErrorTextRejected ||
            ex.Message == SecurityIncidentService.ErrorEvidenceDuplicated ||
            ex.Message.StartsWith("Transición inválida", StringComparison.Ordinal) ||
            ex.Message.StartsWith("Solo un incidente Resuelto", StringComparison.Ordinal) ||
            ex.Message.StartsWith("No se puede investigar", StringComparison.Ordinal))
        {
            return TypedResults.Problem(statusCode: 400, title: "Transición inválida",
                detail: ex.Message,
                type: "https://cmp.example.com/errors/security-incidents/invalid-transition");
        }
    }

    private static ProblemDetails Problem404(Guid id) => new()
    {
        Status = 404,
        Title = "Incidente no encontrado",
        Type = "https://cmp.example.com/errors/security-incidents/not-found",
        Detail = $"No existe el incidente {id}.",
    };

    private static SecurityIncidentResponse ToResponse(SecurityIncident incident) => new(
        incident.Id.Value,
        incident.Title,
        incident.Severity.ToString(),
        incident.Status.ToString(),
        incident.Source.ToString(),
        incident.AffectedCompanyId,
        incident.AssignedToUserId,
        incident.DetectedAt,
        incident.ResolvedAt,
        incident.ClosedAt,
        [.. incident.Timeline.Select(t => new IncidentTimelineEntryResponse(t.EntryId, t.OccurredAt, t.ActorId, t.Entry))],
        [.. incident.ActionsTaken],
        [.. incident.EvidenceDocumentIds],
        incident.PostMortemNotes);

    private static IncidentStatus? ParseStatus(string? value) =>
        Enum.TryParse<IncidentStatus>(value, ignoreCase: true, out var status) ? status : null;

    private static IncidentSeverity? ParseSeverity(string? value) =>
        Enum.TryParse<IncidentSeverity>(value, ignoreCase: true, out var severity) ? severity : null;
}

public sealed record IncidentListRequest(string? Status, string? Severity, Guid? CompanyId, int Limit = 50);

public sealed record OpenIncidentRequest(
    string Title,
    string Severity,
    string Source,
    Guid? AffectedCompanyId,
    string? DedupeKey);

public sealed record AssignIncidentRequest(Guid UserId);

public sealed record IncidentActionRequest(string Action);

public sealed record CloseIncidentRequest(string PostMortemNotes);

public sealed record AddTimelineEntryRequest(string Entry);

public sealed record AttachEvidenceRequest(Guid DocumentId);

public sealed record SecurityIncidentResponse(
    Guid Id,
    string Title,
    string Severity,
    string Status,
    string Source,
    Guid? AffectedCompanyId,
    Guid? AssignedToUserId,
    DateTimeOffset DetectedAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<IncidentTimelineEntryResponse> Timeline,
    IReadOnlyList<string> ActionsTaken,
    IReadOnlyList<Guid> EvidenceDocumentIds,
    string? PostMortemNotes);

public sealed record IncidentTimelineEntryResponse(Guid EntryId, DateTimeOffset OccurredAt, Guid ActorId, string Entry);
