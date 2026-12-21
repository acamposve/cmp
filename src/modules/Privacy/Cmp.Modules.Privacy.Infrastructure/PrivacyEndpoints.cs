using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Cmp.Modules.Privacy.PublicApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Privacy (Doc 13 §5.2). Tres niveles de operación:
/// autoservicio del titular, Company Administrator (RLS de empresa) y Privacy
/// Administrator (supervisión global auditada). Toda operación queda auditada
/// (constitution §16.3). Mensajes en español (constitution §23.1), RFC 9457.
/// </summary>
public static class PrivacyEndpoints
{
    public static IEndpointRouteBuilder MapPrivacyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/privacy").WithTags("Privacy");

        // ==== Consentimientos ====

        // GET /api/v1/privacy/consents — propios (autoservicio) o globales (Privacy Admin).
        group.MapGet("/consents", async (
            ConsentService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var consents = await service.ListByUserAsync(userId.Value, ct);
            return Results.Ok(consents.Select(ToConsentResponse).ToList());
        }).RequireAuthorization();

        // POST /api/v1/privacy/consents — otorgamiento (registro/invitación).
        group.MapPost("/consents", async (
            GrantConsentRequest request,
            ConsentService service,
            ITenantContextAccessor tenantAccessor,
            HttpContext http,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            // LegalBasis llega como texto (contrato OpenAPI: enum de strings); el host
            // no registra JsonStringEnumConverter, así que se valida aquí (400).
            if (!Enum.TryParse<LegalBasis>(request.LegalBasis, ignoreCase: false, out var legalBasis)
                || !Enum.IsDefined(legalBasis))
            {
                return Results.Problem(title: "Validación fallida", statusCode: 400,
                    detail: "Base jurídica inválida.",
                    extensions: new Dictionary<string, object?> { ["code"] = "Privacy.Consent.InvalidLegalBasis" });
            }

            var result = await service.GrantAsync(new GrantConsentCommand(
                userId.Value,
                tenantAccessor.Current.CompanyId,
                request.Purpose,
                legalBasis,
                request.TextVersion,
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.FirstOrDefault(),
                request.EvidenceDocumentId), ct);

            return result.IsSuccess
                ? Results.Created($"/api/v1/privacy/consents/{result.Value.Id.Value}", ToConsentResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/privacy/consents/{id}/revoke — revocación (evidencia intacta).
        group.MapPost("/consents/{id:guid}/revoke", async (
            Guid id,
            RevokeConsentRequest? request,
            ConsentService service,
            ITenantContextAccessor tenantAccessor,
            HttpContext http,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var result = await service.RevokeAsync(new RevokeConsentCommand(
                id,
                userId.Value,
                request?.ReasonCode ?? "user.requested",
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.FirstOrDefault()), ct);

            return result.IsSuccess
                ? Results.Ok(ToConsentResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/privacy/consents/{id}/history — historial append-only.
        group.MapGet("/consents/{id:guid}/history", async (
            Guid id,
            ConsentService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var consent = await service.ListByUserAsync(userId.Value, ct);
            var target = consent.FirstOrDefault(c => c.Id.Value == id);
            if (target is null)
            {
                return Results.Problem(statusCode: 404, title: "No encontrado",
                    extensions: new Dictionary<string, object?> { ["code"] = "Privacy.Consent.NotFound" });
            }

            return Results.Ok(target.History.Select(ToTransitionResponse).ToList());
        }).RequireAuthorization();

        // ==== Solicitudes de titulares (ARCO/GDPR) ====

        // POST /api/v1/privacy/requests — autoservicio (201 + RequestId + DueAt).
        group.MapPost("/requests", async (
            SubmitRequestRequest? request,
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            if (request is null || !Enum.TryParse<DataSubjectRequestType>(request.RequestType, ignoreCase: true, out var type))
            {
                type = DataSubjectRequestType.Access;
            }

            var result = await service.SubmitAsync(userId.Value, tenantAccessor.Current.CompanyId, type, ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/privacy/requests/{result.Value.Id.Value}", ToRequestResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/privacy/requests — cola: titular (propias), Company Admin (su
        // empresa, RLS) o Privacy Admin (global, bypass auditado).
        group.MapGet("/requests", async (
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            // Privacy Admin (bypass de plataforma): cola global auditada (Doc 13 §3.1).
            var list = tenant.IsPlatformAdmin
                ? await service.ListOpenAsync(ct)
                : await service.ListByUserAsync(tenant.UserId.Value, ct);
            return Results.Ok(list.Select(ToRequestResponse).ToList());
        }).RequireAuthorization();

        // GET /api/v1/privacy/requests/{id} — titular (propia) / admins (RLS o global).
        group.MapGet("/requests/{id:guid}", async (
            Guid id,
            IDataSubjectRequestRepository repository,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            var request = await repository.GetByIdAsync(DataSubjectRequestId.From(id), ct);
            if (request is null)
            {
                return Problem404();
            }

            // RLS dual: el titular ve la propia; Company Admin solo su empresa
            // (RLS de BD); Privacy Admin global (bypass auditado).
            var authorized = tenant.IsPlatformAdmin
                || request.UserId == tenant.UserId
                || (request.CompanyId is { } cid && cid == tenant.CompanyId);
            if (!authorized)
            {
                return Problem403();
            }

            return Results.Ok(ToRequestDetail(request));
        }).RequireAuthorization();

        // POST /api/v1/privacy/requests/{id}/assign — asignación interna (Doc 13 §3.1).
        group.MapPost("/requests/{id:guid}/assign", async (
            Guid id,
            AssignRequestRequest request,
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var result = await service.AssignAsync(id, request.AssignedToUserId, userId.Value, ct);
            return result.IsSuccess
                ? Results.Ok(ToRequestResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/privacy/requests/{id}/start-review — Submitted → InReview.
        group.MapPost("/requests/{id:guid}/start-review", async (
            Guid id,
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var result = await service.StartReviewAsync(id, userId.Value, ct);
            return result.IsSuccess
                ? Results.Ok(ToRequestResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/privacy/requests/{id}/approve-erasure — SOLO Privacy Admin
        // (valida bloqueos legales y ejecuta Crypto-Shredding, Doc 13 §4.1-4.2).
        group.MapPost("/requests/{id:guid}/approve-erasure", async (
            Guid id,
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            if (!tenant.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: 403, title: "Prohibido",
                    detail: "La ejecución de Crypto-Shredding es exclusiva del Privacy Administrator (Doc 13 §4.1).",
                    extensions: new Dictionary<string, object?> { ["code"] = "Privacy.Request.OnlyPrivacyAdmin" });
            }

            var result = await service.ApproveErasureAsync(id, tenant.UserId.Value, ct);
            return result.IsSuccess
                ? Results.Ok(ToRequestResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/privacy/requests/{id}/complete — resolución positiva (notes sin PII).
        group.MapPost("/requests/{id:guid}/complete", async (
            Guid id,
            CompleteRequestRequest? request,
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var result = await service.CompleteAsync(id, request?.ResolutionNotes, userId.Value, ct);
            return result.IsSuccess
                ? Results.Ok(ToRequestResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/privacy/requests/{id}/reject — rechazo con motivo obligatorio.
        group.MapPost("/requests/{id:guid}/reject", async (
            Guid id,
            CompleteRequestRequest request,
            DataSubjectRequestService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var userId = RequireUserId(tenantAccessor);
            if (userId is null)
            {
                return Problem401();
            }

            var result = await service.RejectAsync(id, request.ResolutionNotes, userId.Value, ct);
            return result.IsSuccess
                ? Results.Ok(ToRequestResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // ==== Bloqueos legales (Doc 13 §4.2, solo Privacy Admin) ====

        // GET /api/v1/privacy/legal-holds — cola global (Privacy Admin, bypass auditado).
        group.MapGet("/legal-holds", async (
            LegalHoldService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            if (!tenant.IsPlatformAdmin)
            {
                return Problem403LegalHolds();
            }

            return Results.Ok((await service.ListAllAsync(ct)).Select(ToLegalHoldResponse).ToList());
        }).RequireAuthorization();

        // POST /api/v1/privacy/legal-holds — colocación de bloqueo (Privacy Admin).
        group.MapPost("/legal-holds", async (
            PlaceLegalHoldRequest request,
            LegalHoldService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            if (!tenant.IsPlatformAdmin)
            {
                return Problem403LegalHolds();
            }

            if (!Enum.TryParse<LegalHoldType>(request.HoldType, ignoreCase: false, out var holdType)
                || !Enum.IsDefined(holdType))
            {
                return Results.Problem(title: "Validación fallida", statusCode: 400,
                    detail: "Tipo de bloqueo legal inválido.",
                    extensions: new Dictionary<string, object?> { ["code"] = "Privacy.LegalHold.InvalidType" });
            }

            var result = await service.PlaceAsync(new PlaceLegalHoldCommand(
                request.UserId, request.CompanyId, holdType, request.Reason, request.ExpiresAt),
                tenant.UserId.Value, ct);

            return result.IsSuccess
                ? Results.Created($"/api/v1/privacy/legal-holds/{result.Value.Id.Value}", ToLegalHoldResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/privacy/legal-holds/{id}/release — liberación (Privacy Admin).
        group.MapPost("/legal-holds/{id:guid}/release", async (
            Guid id,
            LegalHoldService service,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            if (!tenant.IsPlatformAdmin)
            {
                return Problem403LegalHolds();
            }

            var result = await service.ReleaseAsync(id, tenant.UserId.Value, ct);
            return result.IsSuccess
                ? Results.Ok(ToLegalHoldResponse(result.Value))
                : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/privacy/shredding-executions — evidencia técnica (Privacy Admin).
        group.MapGet("/shredding-executions", async (
            IShreddingExecutionRepository repository,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem401();
            }

            if (!tenant.IsPlatformAdmin)
            {
                return Problem403LegalHolds();
            }

            var executions = await repository.ListRecentAsync(100, ct);
            return Results.Ok(executions.Select(ToExecutionResponse).ToList());
        }).RequireAuthorization();

        return app;
    }

    /// <summary>UserId del titular autenticado (fail-closed sin JWT contextual).</summary>
    private static Guid? RequireUserId(ITenantContextAccessor tenantAccessor) =>
        tenantAccessor.Current.UserId;

    private static IResult Problem401() => Results.Problem(
        statusCode: 401, title: "No autenticado",
        extensions: new Dictionary<string, object?> { ["code"] = "Privacy.Unauthenticated" });

    private static IResult Problem403() => Results.Problem(
        statusCode: 403, title: "Prohibido",
        detail: "No tiene acceso a esta solicitud de privacidad (RLS, Doc 13 §2.2).",
        extensions: new Dictionary<string, object?> { ["code"] = "Privacy.Forbidden" });

    private static IResult Problem403LegalHolds() => Results.Problem(
        statusCode: 403, title: "Prohibido",
        detail: "La gestión de bloqueos legales y evidencias de shredding es exclusiva del Privacy Administrator (Doc 13 §4.2).",
        extensions: new Dictionary<string, object?> { ["code"] = "Privacy.LegalHold.OnlyPrivacyAdmin" });

    private static IResult Problem404() => Results.Problem(
        statusCode: 404, title: "No encontrado",
        extensions: new Dictionary<string, object?> { ["code"] = "Privacy.Request.NotFound" });

    private static object ToConsentResponse(ConsentRecord consent) => new
    {
        consentId = consent.Id.Value,
        userId = consent.UserId,
        companyId = consent.CompanyId,
        purpose = consent.Purpose,
        legalBasis = consent.LegalBasis.ToString(),
        textVersion = consent.TextVersion,
        grantedAt = consent.GrantedAtUtc,
        status = consent.Status.ToString(),
        revokedAt = consent.RevokedAt,
        evidenceDocumentId = consent.EvidenceDocumentId,
    };

    private static object ToTransitionResponse(ConsentTransition transition) => new
    {
        transitionId = transition.TransitionId,
        consentId = transition.ConsentId,
        fromStatus = transition.FromStatus,
        toStatus = transition.ToStatus,
        occurredAt = transition.OccurredAtUtc,
        textVersion = transition.TextVersion,
        reasonCode = transition.ReasonCode,
    };

    private static object ToRequestResponse(DataSubjectRequest request) => new
    {
        requestId = request.Id.Value,
        userId = request.UserId,
        companyId = request.CompanyId,
        requestType = request.RequestType.ToString(),
        status = request.Status.ToString(),
        assignedToUserId = request.AssignedToUserId,
        submittedAt = request.SubmittedAtUtc,
        dueAt = request.DueAtUtc,
        resolvedAt = request.ResolvedAtUtc,
        resolutionNotes = request.ResolutionNotes,
    };

    private static object ToRequestDetail(DataSubjectRequest request) => new
    {
        requestId = request.Id.Value,
        userId = request.UserId,
        companyId = request.CompanyId,
        requestType = request.RequestType.ToString(),
        status = request.Status.ToString(),
        assignedToUserId = request.AssignedToUserId,
        submittedAt = request.SubmittedAtUtc,
        dueAt = request.DueAtUtc,
        resolvedAt = request.ResolvedAtUtc,
        resolutionNotes = request.ResolutionNotes,
        history = request.History.Select(t => new
        {
            transitionId = t.TransitionId,
            kind = t.Kind.ToString(),
            fromStatus = t.FromStatus?.ToString(),
            toStatus = t.ToStatus?.ToString(),
            assignedToUserId = t.AssignedToUserId,
            occurredAt = t.OccurredAtUtc,
            notes = t.Notes,
        }).ToList(),
    };

    private static object ToLegalHoldResponse(LegalHold hold) => new
    {
        holdId = hold.Id.Value,
        userId = hold.UserId,
        companyId = hold.CompanyId,
        holdType = hold.HoldType.ToString(),
        reason = hold.Reason,
        createdAt = hold.CreatedAtUtc,
        expiresAt = hold.ExpiresAtUtc,
        status = hold.Status.ToString(),
        releasedAt = hold.ReleasedAtUtc,
        releasedByUserId = hold.ReleasedByUserId,
    };

    private static object ToExecutionResponse(ShreddingExecution execution) => new
    {
        executionId = execution.Id.Value,
        userId = execution.UserId,
        requestId = execution.RequestId,
        executedAt = execution.ExecutedAtUtc,
        executedByUserId = execution.ExecutedByUserId,
        verification = execution.Verification.ToString(),
        keysDestroyed = execution.KeysDestroyed,
        evidenceNotes = execution.EvidenceNotes,
    };

    private static IResult MapError(Error error) => error.Type switch
    {
        ErrorType.Validation => Results.Problem(
            title: "Validación fallida", statusCode: 400, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.NotFound => Results.Problem(
            title: "No encontrado", statusCode: 404, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.Conflict => Results.Problem(
            title: "Conflicto", statusCode: 409, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.Forbidden => Results.Problem(
            title: "Prohibido", statusCode: 403, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        _ => Results.Problem(
            title: "Error interno", statusCode: 500, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            })
    };
}

// ==== Contratos de request de los endpoints (Doc 13 §5.2) ====

public sealed record GrantConsentRequest(
    string Purpose,
    string LegalBasis,
    string TextVersion,
    Guid? EvidenceDocumentId);

public sealed record RevokeConsentRequest(string? ReasonCode);

public sealed record SubmitRequestRequest(string RequestType);

public sealed record AssignRequestRequest(Guid AssignedToUserId);

public sealed record CompleteRequestRequest(string? ResolutionNotes);

public sealed record PlaceLegalHoldRequest(
    Guid UserId,
    Guid? CompanyId,
    string HoldType,
    string Reason,
    DateTimeOffset? ExpiresAt);
