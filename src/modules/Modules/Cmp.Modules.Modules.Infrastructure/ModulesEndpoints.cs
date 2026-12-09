using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Modules.Application;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.Modules.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Modules (Doc 06 §5.2). Catálogo global: lectura
/// pública autenticada; escritura exclusiva de CMP Admin. Toda operación de
/// escritura se audita (Doc 06 §5.2 nota).
/// </summary>
public static class ModulesEndpoints
{
    public static IEndpointRouteBuilder MapModulesEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Modules");

        // GET /api/v1/products/{productId}/modules — lectura autenticada (Doc 06 §5.2).
        var byProduct = app.MapGroup("/api/v1/products/{productId:guid}/modules").WithTags("Modules");

        byProduct.MapGet("/", async (Guid productId, Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListModulesByProductQuery(productId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/products/{productId}/modules — CMP Admin Full (Doc 06 §5.2).
        byProduct.MapPost("/", async (
            Guid productId,
            RegisterProductModuleRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    detail: "La escritura del catálogo global es exclusiva de CMP Admin (Doc 06 §5.2).");
            }

            var result = await mediator.Send(new RegisterProductModuleCommand(
                productId, request.Code, request.Name, request.Description, request.IsCore), ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/modules/{result.Value}", new { id = result.Value })
                : MapError(result.Error);
        }).RequireAuthorization();

        // PUT /api/v1/modules/{id} — CMP Admin Full (Doc 06 §5.2).
        group.MapPut("/modules/{id:guid}", async (
            Guid id,
            UpdateProductModuleRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    detail: "La escritura del catálogo global es exclusiva de CMP Admin (Doc 06 §5.2).");
            }

            var result = await mediator.Send(new UpdateProductModuleCommand(
                id, request.Name, request.Description, request.IsCore), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/modules/{id}/deprecate — CMP Admin Full (Doc 06 §3.2).
        group.MapPost("/modules/{id:guid}/deprecate", async (
            Guid id,
            ModuleTransitionRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    detail: "La escritura del catálogo global es exclusiva de CMP Admin (Doc 06 §5.2).");
            }

            var result = await mediator.Send(new DeprecateProductModuleCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/modules/{id}/retire — CMP Admin Full (Doc 06 §3.2). El módulo
        // core activo se rechaza en el agregado (invariante Doc 06 §3.2).
        group.MapPost("/modules/{id:guid}/retire", async (
            Guid id,
            ModuleTransitionRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    detail: "La escritura del catálogo global es exclusiva de CMP Admin (Doc 06 §5.2).");
            }

            var result = await mediator.Send(new RetireProductModuleCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        return app;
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

/// <summary>Request de registro de módulo (Doc 06 §5.2).</summary>
public sealed record RegisterProductModuleRequest(
    string Code, string Name, string? Description, bool IsCore);

/// <summary>Request de actualización de módulo.</summary>
public sealed record UpdateProductModuleRequest(string Name, string? Description, bool IsCore);

/// <summary>Request de deprecación de módulo (motivo obligatorio).</summary>
public sealed record ModuleTransitionRequest(string Reason);
