using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Subscriptions.Application;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.Subscriptions.Infrastructure;

/// <summary>Endpoints Minimal API del módulo Subscriptions (Doc 07 §6.3).</summary>
public static class SubscriptionsEndpoints
{
    public static IEndpointRouteBuilder MapSubscriptionsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/subscriptions").WithTags("Subscriptions");

        // POST /api/v1/subscriptions — contratación directa (CMP Admin, constitution §8.1).
        group.MapPost("/", async (RegisterSubscriptionRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "subscriptions.register");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new RegisterSubscriptionCommand(
                request.CompanyId, request.ProductId, request.BillingCycle,
                request.UserQuotaLimit, request.ContractedModuleIds, request.ContractedCapabilityKeys), ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/subscriptions/{result.Value}", new { id = result.Value })
                : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/subscriptions (Company Administrator propias; CMP Admin todas).
        group.MapGet("/", async (Mediator mediator, ITenantContextAccessor tenantAccessor, CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            var query = tenant.IsPlatformAdmin
                ? new ListSubscriptionsQuery(null)
                : new ListSubscriptionsQuery(tenant.CompanyId);
            var result = await mediator.Send(query, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/subscriptions/{id} (aislamiento por RLS: 404 cross-tenant).
        group.MapGet("/{id:guid}", async (Guid id, Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetSubscriptionByIdQuery(id), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // PUT /api/v1/subscriptions/{id}/scope (CMP Admin).
        group.MapPut("/{id:guid}/scope", async (Guid id, UpdateScopeRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "subscriptions.update_scope");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new UpdateSubscriptionScopeCommand(
                id, request.UserQuotaLimit, request.ContractedModuleIds, request.ContractedCapabilityKeys), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/subscriptions/{id}/renew (constitution §8.3).
        group.MapPost("/{id:guid}/renew", async (Guid id, RenewRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "subscriptions.renew");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new RenewSubscriptionCommand(id, request.NewPeriodEnd), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/subscriptions/{id}/cancel — exclusivo de CMP Admin (constitution §8.4).
        group.MapPost("/{id:guid}/cancel", async (Guid id, TransitionRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "subscriptions.cancel");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new CancelSubscriptionCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        return app;
    }

    /// <summary>Endpoints de mora (invocados por BillingDocuments/Worker, constitution §10.2-10.3).</summary>
    public static IEndpointRouteBuilder MapSubscriptionLifecycleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/subscriptions/suspend-delinquency", async (DelinquencyRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "subscriptions.suspend_delinquency");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(
                new SuspendSubscriptionForDelinquencyCommand(request.CompanyId, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        app.MapPost("/api/v1/subscriptions/reactivate", async (CompanyRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "subscriptions.reactivate");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new ReactivateSubscriptionsCommand(request.CompanyId), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        return app;
    }

    private static IResult? EnsurePlatformAdmin(ITenantContextAccessor tenantAccessor, string operation)
    {
        var tenant = tenantAccessor.Current;
        return tenant.IsPlatformAdmin
            ? null
            : Results.Problem(statusCode: 403, title: "forbidden",
                detail: "La administración de suscripciones es exclusiva de CMP Admin (constitution §8.4).");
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

public sealed record RegisterSubscriptionRequest(
    Guid CompanyId,
    Guid ProductId,
    string BillingCycle,
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys);

public sealed record UpdateScopeRequest(
    int UserQuotaLimit,
    IReadOnlyList<Guid> ContractedModuleIds,
    IReadOnlyList<string> ContractedCapabilityKeys);

public sealed record RenewRequest(DateTimeOffset NewPeriodEnd);

public sealed record TransitionRequest(string Reason);

public sealed record DelinquencyRequest(Guid CompanyId, string Reason);

public sealed record CompanyRequest(Guid CompanyId);
