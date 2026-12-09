using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Licenses.Application;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.Licenses.Infrastructure;

/// <summary>Endpoints Minimal API del módulo Licenses (Doc 07 §6.3).</summary>
public static class LicensesEndpoints
{
    public static IEndpointRouteBuilder MapLicensesEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/licenses");

        // GET /api/v1/licenses (Company Administrator propias; CMP Admin todas).
        group.MapGet("/", async (Mediator mediator, ITenantContextAccessor tenantAccessor, CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            var query = tenant.IsPlatformAdmin
                ? new ListLicensesQuery(null)
                : new ListLicensesQuery(tenant.CompanyId);
            var result = await mediator.Send(query, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/licenses/{id}/revoke (CMP Admin, constitution §11.8).
        group.MapPost("/{id:guid}/revoke", async (Guid id, RevokeRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor);
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new RevokeLicenseCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // ==== Producto M2M (X-CMP-Product-Id, Doc 07 §6.3) ====

        // POST /api/v1/licenses/lease: emite el Signed License Lease ES256 de 72 h.
        group.MapPost("/lease", async (HttpContext http, LeaseRequest request,
            Mediator mediator,
            CancellationToken ct) =>
        {
            var companyId = ResolveCompanyId(http, request);
            if (companyId is null)
            {
                return Results.Problem(statusCode: 401, title: "unauthenticated",
                    detail: "No se pudo resolver la empresa del contexto (token contextual o X-CMP-Company-Id).");
            }

            var productId = ResolveProductId(http, request);
            if (productId is null)
            {
                return Results.Problem(statusCode: 400, title: "bad_request",
                    detail: "Falta el identificador de producto (X-CMP-Product-Id o body.productId).");
            }

            var result = await mediator.Send(new IssueSignedLeaseCommand(companyId.Value, productId.Value), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/licenses/status: estado de licencia para el producto (M2M).
        group.MapGet("/status", async (HttpContext http, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = ResolveCompanyId(http, null);
            var productId = ResolveProductId(http, null);
            if (companyId is null || productId is null)
            {
                return Results.Problem(statusCode: 400, title: "bad_request",
                    detail: "Falta la empresa o el producto del contexto (X-CMP-Company-Id / X-CMP-Product-Id).");
            }

            var result = await mediator.Send(new GetLicenseByCompanyAndProductQuery(companyId.Value, productId.Value), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        return app;
    }

    private static Guid? ResolveCompanyId(HttpContext http, LeaseRequest? request)
    {
        // 1. Token contextual (claim company_id, Doc 04 §4.1).
        if (http.User.FindFirst("company_id") is { } claim && Guid.TryParse(claim.Value, out var fromToken))
        {
            return fromToken;
        }

        // 2. Cabecera M2M del producto satélite.
        if (http.Request.Headers.TryGetValue("X-CMP-Company-Id", out var header)
            && Guid.TryParse(header.FirstOrDefault(), out var fromHeader))
        {
            return fromHeader;
        }

        return request?.CompanyId;
    }

    private static Guid? ResolveProductId(HttpContext http, LeaseRequest? request)
    {
        if (http.Request.Headers.TryGetValue("X-CMP-Product-Id", out var header)
            && Guid.TryParse(header.FirstOrDefault(), out var fromHeader))
        {
            return fromHeader;
        }

        return request?.ProductId;
    }

    private static IResult? EnsurePlatformAdmin(ITenantContextAccessor tenantAccessor)
    {
        return tenantAccessor.Current.IsPlatformAdmin
            ? null
            : Results.Problem(statusCode: 403, title: "forbidden",
                detail: "La revocación de licencias es exclusiva de CMP Admin (constitution §8.4, §11.8).");
    }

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
        _ => Results.Problem(statusCode: 500, title: "Error interno", extensions: new Dictionary<string, object?>
        {
            ["code"] = error.Code
        }),
    };
}

public sealed record LeaseRequest(Guid? CompanyId, Guid? ProductId);

public sealed record RevokeRequest(string Reason);
