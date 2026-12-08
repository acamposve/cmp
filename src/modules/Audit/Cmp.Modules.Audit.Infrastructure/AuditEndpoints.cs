using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Audit.PublicApi;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Audit (Doc 11 §6.3). Todos requieren CMP Admin
/// (Doc 11 §6.1 regla 2) y generan auto-auditoría del acceso (Doc 11 §5).
/// </summary>
public static class AuditEndpoints
{
    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/audit").WithTags("Audit");

        // GET /api/v1/audit/entries — consulta paginada (solo CMP Admin, Doc 11 §6.3).
        // GET /api/v1/audit/entries — consulta paginada (solo CMP Admin, Doc 11 §6.3).
        group.MapGet("/entries", async (
            Guid? companyId,
            string? category,
            Guid? actorId,
            string? entity,
            Guid? entityId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            int? page,
            int? pageSize,
            ITenantContextAccessor tenantAccessor,
            IAuditApi auditApi,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Results.Json(
                    AuditProblem("Audit.Forbidden", 403, "Solo CMP Admin puede consultar la auditoría global."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // Auto-auditoría del acceso (Doc 11 §5): filtros aplicados, sin resultados.
            await auditApi.RecordAsync(BuildAccessDraft(tenant, httpContext, new Dictionary<string, object?>
            {
                ["companyId"] = companyId,
                ["category"] = category,
                ["actorId"] = actorId,
                ["entity"] = entity,
                ["fromUtc"] = fromUtc,
                ["toUtc"] = toUtc,
                ["page"] = page <= 0 ? 1 : page,
            }), ct);

            AuditCategoryDto? parsedCategory = null;
            if (!string.IsNullOrEmpty(category)
                && Enum.TryParse<AuditCategoryDto>(category, ignoreCase: true, out var parsed))
            {
                parsedCategory = parsed;
            }

            var result = await auditApi.QueryAsync(new AuditQueryFilter(
                companyId, parsedCategory, actorId, entity, entityId, fromUtc, toUtc,
                page is null or < 1 ? 1 : page.Value,
                pageSize is null or < 1 or > 200 ? 50 : pageSize.Value), ct);

            return Results.Ok(result);
        });

        // GET /api/v1/audit/entries/{id} — entrada individual (solo CMP Admin).
        group.MapGet("/entries/{id:guid}", async (
            Guid id,
            ITenantContextAccessor tenantAccessor,
            IAuditApi auditApi,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Results.Json(
                    AuditProblem("Audit.Forbidden", 403, "Solo CMP Admin puede consultar la auditoría global."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            await auditApi.RecordAsync(BuildAccessDraft(tenant, httpContext,
                new Dictionary<string, object?> { ["entryId"] = id }), ct);

            var result = await auditApi.QueryAsync(
                new AuditQueryFilter(EntityId: id, PageSize: 1), ct);
            var entry = result.Items.FirstOrDefault(e => e.Id == id);

            return entry is null
                ? Results.Json(
                    AuditProblem("Audit.NotFound", 404, "Entrada de auditoría no encontrada."),
                    statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(entry);
        });

        // POST /api/v1/audit/verify-chain — verificación bajo demanda (Doc 11 §6.3).
        group.MapPost("/verify-chain", async (
            VerifyChainRequest? request,
            ITenantContextAccessor tenantAccessor,
            IAuditApi auditApi,
            HttpContext httpContext,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Results.Json(
                    AuditProblem("Audit.Forbidden", 403, "Solo CMP Admin puede verificar la cadena."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var now = DateTimeOffset.UtcNow;
            var toMonth = request?.ToMonth is { } to ? new DateOnly(to.Year, to.Month, 1) : new DateOnly(now.Year, now.Month, 1);
            var fromMonth = request?.FromMonth is { } from ? new DateOnly(from.Year, from.Month, 1) : toMonth.AddMonths(-1);

            var result = await auditApi.VerifyChainAsync(fromMonth, toMonth, ct);

            // Auto-auditoría de la verificación (Doc 11 §5: ChainVerificationExecuted).
            await auditApi.RecordAsync(BuildAccessDraft(tenant, httpContext, new Dictionary<string, object?>
            {
                ["operation"] = "ChainVerificationExecuted",
                ["fromMonth"] = fromMonth.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                ["toMonth"] = toMonth.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                ["isValid"] = result.IsValid,
                ["entriesVerified"] = result.EntriesVerified,
            }), ct);

            return Results.Ok(result);
        });

        return app;
    }

    private static PublicApi.AuditEntryDraft BuildAccessDraft(
        TenantContext tenant, HttpContext httpContext, Dictionary<string, object?> filters)
    {
        var connection = httpContext.Connection;
        return new PublicApi.AuditEntryDraft(
            AuditCategoryDto.Security,
            tenant.UserId.HasValue ? AuditActorTypeDto.User : AuditActorTypeDto.System,
            tenant.UserId ?? Guid.CreateVersion7(),
            tenant.CompanyId,
            "AuditAccessPerformed",
            "AuditEntry",
            Guid.CreateVersion7(),
            null,
            JsonSerializer.SerializeToDocument(filters),
            new AuditOriginDto(
                connection.RemoteIpAddress?.ToString(),
                httpContext.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua[..Math.Min(ua.Length, 512)] : null,
                Environment.MachineName),
            tenant.CorrelationId);
    }

    private static object AuditProblem(string code, int status, string detail) => new
    {
        type = $"https://tools.ietf.org/html/rfc9110#section-15.5.{status - 400 + 1}",
        title = status == 403 ? "Prohibido" : "No encontrado",
        status,
        code,
        detail,
    };
}

/// <summary>Solicitud de verificación de cadena bajo demanda (Doc 11 §6.3).</summary>
public sealed record VerifyChainRequest(DateOnly? FromMonth, DateOnly? ToMonth);
