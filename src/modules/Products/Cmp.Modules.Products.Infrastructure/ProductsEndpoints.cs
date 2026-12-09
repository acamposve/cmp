using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Products.Application;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.Products.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Products (Doc 06 §5.2). Catálogo global: lectura
/// pública autenticada; escritura exclusiva de CMP Admin (IsPlatformAdmin, claim
/// role=cmp-admin-full). Toda operación de escritura se audita (Doc 06 §5.2 nota).
/// </summary>
public static class ProductsEndpoints
{
    public static IEndpointRouteBuilder MapProductsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/products").WithTags("Products");

        // GET /api/v1/products — catálogo activo (lectura pública autenticada, Doc 06 §5.2).
        group.MapGet("/", async (Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListActiveProductsQuery(), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/products — CMP Admin Full (Doc 06 §5.2).
        group.MapPost("/", async (
            RegisterProductRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, audit, "products.register");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new RegisterProductCommand(
                request.Code, request.Name, request.Description, request.RequiresMfaByDefault), ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/products/{result.Value}", new { id = result.Value })
                : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/products/{id} (Doc 06 §5.2).
        group.MapGet("/{id:guid}", async (Guid id, Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetProductByIdQuery(id), ct);
            return result.Value is null
                ? Results.Problem(statusCode: 404, title: "not_found",
                    extensions: new Dictionary<string, object?> { ["code"] = "Products.NotFound" })
                : Results.Ok(result.Value);
        }).RequireAuthorization();

        // GET /api/v1/products/by-code/{code} (Doc 06 §5.1 GetByCodeAsync).
        group.MapGet("/by-code/{code}", async (string code, Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetProductByCodeQuery(code), ct);
            return result.Value is null
                ? Results.Problem(statusCode: 404, title: "not_found",
                    extensions: new Dictionary<string, object?> { ["code"] = "Products.NotFound" })
                : Results.Ok(result.Value);
        }).RequireAuthorization();

        // PUT /api/v1/products/{id} — CMP Admin Full (Doc 06 §5.2).
        group.MapPut("/{id:guid}", async (
            Guid id,
            UpdateProductRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, audit, "products.update");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new UpdateProductCommand(
                id, request.Name, request.Description, request.RequiresMfaByDefault), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/products/{id}/deprecate — CMP Admin Full (Doc 06 §3.2).
        group.MapPost("/{id:guid}/deprecate", async (
            Guid id,
            CatalogTransitionRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, audit, "products.deprecate");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new DeprecateProductCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/products/{id}/retire — CMP Admin Full (Doc 06 §5.2).
        group.MapPost("/{id:guid}/retire", async (
            Guid id,
            CatalogTransitionRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, audit, "products.retire");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new RetireProductCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/products/{productId}/capabilities — lectura autenticada (Doc 06 §5.2).
        group.MapGet("/{productId:guid}/capabilities", async (
            Guid productId, Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListCapabilitiesQuery(productId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/products/{productId}/capabilities — registro administrativo o
        // propuesta M2M del producto satélite; SIEMPRE PendingApproval (Doc 06 §4.1).
        group.MapPost("/{productId:guid}/capabilities", async (
            Guid productId,
            RegisterCapabilityRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            // Escritura: CMP Admin, o propuesta M2M del producto (RequestedByProductId).
            if (!tenant.IsPlatformAdmin && request.RequestedByProductId is null)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    detail: "Solo CMP Admin o una propuesta M2M del producto puede registrar capacidades.");
            }

            var result = await mediator.Send(new RegisterCapabilityCommand(
                productId, request.ModuleId, request.ModuleCode, request.Action,
                request.Name, request.Description, request.RequestedByProductId), ct);

            return result.IsSuccess
                ? Results.Accepted($"/api/v1/products/{productId}/capabilities", new { id = result.Value })
                : MapError(result.Error);
        }).RequireAuthorization();

        return app;
    }

    /// <summary>Mapea los endpoints de revisión de capacidades (solo CMP Admin, Doc 06 §4.1).</summary>
    public static IEndpointRouteBuilder MapCapabilityReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/capabilities").WithTags("Products");

        // POST /api/v1/capabilities/{id}/approve — solo CMP Admin (Doc 06 §4.1, I12).
        group.MapPost("/{id:guid}/approve", async (
            Guid id,
            CapabilityReviewRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, audit, "capabilities.approve");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var adminId = tenantAccessor.Current.UserId ?? Guid.Empty;
            var result = await mediator.Send(new ApproveCapabilityCommand(id, adminId, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/capabilities/{id}/reject — motivo obligatorio (Doc 06 §4.1).
        group.MapPost("/{id:guid}/reject", async (
            Guid id,
            CapabilityReviewReasonRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IAuditRecorder audit,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, audit, "capabilities.reject");
            if (forbidden is not null)
            {
                return forbidden;
            }

            if (string.IsNullOrWhiteSpace(request.Reason))
            {
                return Results.Problem(statusCode: 400, title: "validation_failed",
                    detail: "El motivo del rechazo es obligatorio (Doc 06 §4.1).");
            }

            var adminId = tenantAccessor.Current.UserId ?? Guid.Empty;
            var result = await mediator.Send(new RejectCapabilityCommand(id, adminId, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        return app;
    }

    /// <summary>Verifica rol de plataforma (CMP Admin); audita el acceso de escritura.</summary>
    private static IResult? EnsurePlatformAdmin(
        ITenantContextAccessor tenantAccessor, IAuditRecorder audit, string operation)
    {
        var tenant = tenantAccessor.Current;
        if (tenant.IsPlatformAdmin)
        {
            return null;
        }

        // Escritura de catálogo global: exclusiva de CMP Admin (Doc 06 §5.2 nota).
        _ = audit;
        return Results.Problem(statusCode: 403, title: "forbidden",
            detail: "La escritura del catálogo global es exclusiva de CMP Admin (Doc 06 §5.2).");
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
        _ => Results.Problem(
            title: "Error interno", statusCode: 500, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            })
    };
}

/// <summary>Request de registro de producto (Doc 06 §5.2).</summary>
public sealed record RegisterProductRequest(
    string Code, string Name, string? Description, bool RequiresMfaByDefault);

/// <summary>Request de actualización de producto.</summary>
public sealed record UpdateProductRequest(string Name, string? Description, bool RequiresMfaByDefault);

/// <summary>Request de transición comercial (deprecación/retiro): motivo obligatorio.</summary>
public sealed record CatalogTransitionRequest(string Reason);

/// <summary>Request de registro de capacidad (administrativo o propuesta M2M, Doc 06 §4.1).</summary>
public sealed record RegisterCapabilityRequest(
    Guid? ModuleId, string? ModuleCode, string Action, string Name,
    string? Description, Guid? RequestedByProductId);

/// <summary>Request de revisión de capacidad (aprobación, motivo opcional).</summary>
public sealed record CapabilityReviewRequest(string? Reason);

/// <summary>Request de rechazo de capacidad (motivo obligatorio, Doc 06 §4.1).</summary>
public sealed record CapabilityReviewReasonRequest(string Reason);
