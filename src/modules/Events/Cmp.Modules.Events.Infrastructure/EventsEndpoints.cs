using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.PublicApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>
/// Endpoints del módulo Events (Doc 10 §7.2): administración de suscripciones
/// webhook y Dead Letter (CMP Admin) y Sync Digest M2M (Doc 09 §5).
/// </summary>
public static class EventsEndpoints
{
    public static IEndpointRouteBuilder MapEventsEndpoints(this IEndpointRouteBuilder app)
    {
        // ==== Administración de suscripciones webhook (CMP Admin, Doc 10 §7.2) ====
        var webhooks = app.MapGroup("/api/v1/webhooks/subscriptions").WithTags("Events");

        webhooks.MapGet("/", async (IEventsApi eventsApi, CancellationToken ct) =>
            Results.Ok(await eventsApi.ListSubscriptionsAsync(ct)));

        webhooks.MapPost("/", async (
            CreateWebhookSubscriptionRequest request,
            ITenantContextAccessor tenantAccessor,
            IEventsApi eventsApi,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Results.Json(Problem("Events.Forbidden", 403, "Solo CMP Admin gestiona suscripciones webhook."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var reveal = await eventsApi.CreateSubscriptionAsync(request, ct);
            return Results.Created($"/api/v1/webhooks/subscriptions/{reveal.SubscriptionId}", reveal);
        });

        webhooks.MapPost("/{id:guid}/rotate-secret", async (
            Guid id, ITenantContextAccessor tenantAccessor, IEventsApi eventsApi, CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Json(Problem("Events.Forbidden", 403, "Solo CMP Admin rota secretos."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            try
            {
                var reveal = await eventsApi.RotateSecretAsync(id, ct);
                return Results.Ok(reveal);
            }
            catch (InvalidOperationException)
            {
                return Results.Json(Problem("Events.NotFound", 404, "Suscripción no encontrada."),
                    statusCode: StatusCodes.Status404NotFound);
            }
        });

        webhooks.MapDelete("/{id:guid}", async (
            Guid id, ITenantContextAccessor tenantAccessor, IEventsApi eventsApi, CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Json(Problem("Events.Forbidden", 403, "Solo CMP Admin desactiva suscripciones."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            await eventsApi.DeactivateSubscriptionAsync(id, ct);
            return Results.NoContent();
        });

        // ==== Dead Letter (Doc 10 §5.5) ====
        var deadLetter = app.MapGroup("/api/v1/events/dead-letter").WithTags("Events");

        deadLetter.MapGet("/", async (IEventsApi eventsApi, CancellationToken ct) =>
            Results.Ok(await eventsApi.GetDeadLettersAsync(ct)));

        deadLetter.MapPost("/{deliveryId:guid}/reprocess", async (
            Guid deliveryId, ITenantContextAccessor tenantAccessor, IEventsApi eventsApi, CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Json(Problem("Events.Forbidden", 403, "Solo CMP Admin reprocesa Dead Letter."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var requeued = await eventsApi.ReprocessDeadLetterAsync(deliveryId, ct);
            return requeued ? Results.Ok(new { requeued = true }) : Results.NotFound();
        });

        deadLetter.MapPost("/reprocess-batch", async (
            string? eventType, ITenantContextAccessor tenantAccessor, IEventsApi eventsApi, CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin)
            {
                return Results.Json(Problem("Events.Forbidden", 403, "Solo CMP Admin reprocesa Dead Letter."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var count = await eventsApi.ReprocessDeadLetterBatchAsync(eventType, ct);
            return Results.Ok(new { requeued = count });
        });

        // ==== Sync Digest (Doc 10 §6.4, Doc 09 §5): reconciliación pull M2M ====
        app.MapGet("/api/v1/sync/digest", async (
            Guid? companyId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            IEventsApi eventsApi,
            CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var digest = await eventsApi.GetSyncDigestAsync(
                companyId,
                fromUtc ?? now.AddDays(-7),
                toUtc ?? now,
                ct);
            return Results.Ok(digest);
        });

        return app;
    }

    private static object Problem(string code, int status, string detail) => new
    {
        type = $"https://cmp.example.com/problems/{code}",
        title = status switch
        {
            403 => "Forbidden",
            404 => "Not Found",
            _ => "Bad Request",
        },
        status,
        detail,
        code,
    };
}
