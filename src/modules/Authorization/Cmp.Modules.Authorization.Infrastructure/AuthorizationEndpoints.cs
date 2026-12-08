using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Application.Handlers;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.Authorization.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Authorization (Doc 05 §5.2). El CompanyId de
/// autorización proviene SIEMPRE de ITenantContextAccessor (claim company_id del
/// JWT, constitution §4.2); recursos de otra empresa responden 404 (anti-enumeración).
/// </summary>
public static class AuthorizationEndpoints
{
    public static IEndpointRouteBuilder MapAuthorizationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Authorization");

        // GET /api/v1/roles — roles estándar + personalizados de la empresa.
        group.MapGet("/roles", async (
            ITenantContextAccessor tenantAccessor,
            Mediator mediator,
            CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new ListRolesQuery(companyId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        });

        // POST /api/v1/roles — crea rol personalizado (techo del plan validado).
        group.MapPost("/roles", async (
            CreateRoleRequest request,
            ITenantContextAccessor tenantAccessor,
            Mediator mediator,
            CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new CreateCustomRoleCommand(
                companyId, request.Name, request.Permissions), ct);

            return result.IsSuccess
                ? Results.Created($"/api/v1/roles/{result.Value.RoleId}", result.Value)
                : MapError(result.Error);
        });

        // PUT /api/v1/roles/{id} — actualiza rol personalizado propio.
        group.MapPut("/roles/{id:guid}", async (
            Guid id, UpdateRoleRequest request, ITenantContextAccessor tenantAccessor, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new UpdateCustomRoleCommand(
                companyId, id, request.Name, request.Permissions), ct);

            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        });

        // DELETE /api/v1/roles/{id} — elimina rol personalizado propio sin asignaciones.
        group.MapDelete("/roles/{id:guid}", async (
            Guid id, ITenantContextAccessor tenantAccessor, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new DeleteCustomRoleCommand(companyId, id), ct);
            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        });

        // PUT /api/v1/memberships/{id}/roles — asigna rol principal por producto.
        group.MapPut("/memberships/{id:guid}/roles", async (
            Guid id, AssignRoleRequest request, ITenantContextAccessor tenantAccessor, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new AssignMembershipProductRoleCommand(
                companyId, id, request.ProductId, request.RoleId, tenantAccessor.Current.UserId ?? Guid.Empty), ct);

            return result.IsSuccess ? Results.Ok(new { membershipId = id }) : MapError(result.Error);
        });

        // POST /api/v1/memberships/{id}/permissions/overrides — agrega override.
        group.MapPost("/memberships/{id:guid}/permissions/overrides", async (
            Guid id, AddOverrideRequest request, ITenantContextAccessor tenantAccessor, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new AddPermissionOverrideCommand(
                companyId, id, request.UserId, request.PermissionKey, request.Effect,
                request.ExpiresAt, tenantAccessor.Current.UserId ?? Guid.Empty), ct);

            return result.IsSuccess
                ? Results.Created($"/api/v1/memberships/{id}/permissions/overrides/{result.Value.OverrideId}", result.Value)
                : MapError(result.Error);
        });

        // DELETE /api/v1/memberships/{id}/permissions/overrides/{overrideId}.
        group.MapDelete("/memberships/{id:guid}/permissions/overrides/{overrideId:guid}", async (
            Guid id, Guid overrideId, ITenantContextAccessor tenantAccessor, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new RevokePermissionOverrideCommand(
                companyId, id, overrideId, tenantAccessor.Current.UserId ?? Guid.Empty), ct);

            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        });

        // GET /api/v1/memberships/{id}/effective-permissions — permisos efectivos.
        group.MapGet("/memberships/{id:guid}/effective-permissions", async (
            Guid id, Guid? productId, ITenantContextAccessor tenantAccessor, Mediator mediator, CancellationToken ct) =>
        {
            var companyId = RequireCompany(tenantAccessor);
            var result = await mediator.Send(new GetEffectivePermissionsQuery(
                id, productId ?? Guid.Empty), ct);

            return result.IsSuccess
                ? Results.Ok(new { membershipId = id, permissions = result.Value.Select(p => p.Value) })
                : MapError(result.Error);
        });

        return app;
    }

    /// <summary>Exige contexto de empresa; sin él, fail-closed 403 (Doc 03 §4.1).</summary>
    private static Guid RequireCompany(ITenantContextAccessor tenantAccessor)
        => tenantAccessor.Current.CompanyId
           ?? throw new InvalidOperationException("Contexto de empresa requerido.");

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

public sealed record CreateRoleRequest(string Name, IReadOnlyList<string> Permissions);

public sealed record UpdateRoleRequest(string Name, IReadOnlyList<string> Permissions);

public sealed record AssignRoleRequest(Guid ProductId, Guid RoleId);

public sealed record AddOverrideRequest(Guid UserId, string PermissionKey, string Effect, DateTimeOffset? ExpiresAt);
