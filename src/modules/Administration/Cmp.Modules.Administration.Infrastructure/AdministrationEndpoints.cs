using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Administration.Application;
using Cmp.Modules.Administration.PublicApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Administration.Infrastructure;

/// <summary>
/// Endpoints REST del dashboard administrativo (Doc 15 §6.2): SOLO LECTURA,
/// exclusivos del CMP Admin (IsPlatformAdmin). Ningún endpoint muta estado de
/// negocio (prueba I23) y ninguno expone importes (Doc 15 §5.2 regla 1).
/// Errores RFC 9457 con X-Correlation-Id.
/// </summary>
public static class AdministrationEndpoints
{
    public static IEndpointRouteBuilder MapAdministrationEndpoints(this IEndpointRouteBuilder app)
    {
        var administration = app.MapGroup("/api/v1/administration")
            .WithTags("Administration");

        administration.MapGet("/dashboard", GetDashboardAsync).RequireAuthorization();
        administration.MapGet("/events-distribution", GetEventDistributionAsync).RequireAuthorization();
        administration.MapGet("/worker-health", GetWorkerHealthAsync).RequireAuthorization();

        return app;
    }

    private static ProblemHttpResult Problem403() =>
        TypedResults.Problem(statusCode: 403, title: "Forbidden",
            detail: "El dashboard es la vista operativa del CMP Admin (Doc 15 §5.2).",
            type: "https://cmp.example.com/errors/administration/only-platform-admin");

    private static bool IsPlatformAdmin(ITenantContextAccessor tenantAccessor) => tenantAccessor.Current.IsPlatformAdmin;

    private static async Task<IResult> GetDashboardAsync(
        ITenantContextAccessor tenantAccessor,
        DashboardService dashboard,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var summary = await dashboard.GetDashboardSummaryAsync(ct);
        return TypedResults.Ok(ToSummaryResponse(summary));
    }

    private static async Task<IResult> GetEventDistributionAsync(
        ITenantContextAccessor tenantAccessor,
        DashboardService dashboard,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var distribution = await dashboard.GetEventDistributionAsync(ct);
        return TypedResults.Ok(new
        {
            deliveredLast24h = distribution.DeliveredLast24h,
            pending = distribution.Pending,
            deadLetter = distribution.DeadLetter,
            averageDeliverySeconds = distribution.AverageDeliverySeconds,
        });
    }

    private static async Task<IResult> GetWorkerHealthAsync(
        ITenantContextAccessor tenantAccessor,
        DashboardService dashboard,
        CancellationToken ct)
    {
        if (!IsPlatformAdmin(tenantAccessor))
        {
            return Problem403();
        }

        var health = await dashboard.GetWorkerHealthAsync(ct);
        return TypedResults.Ok(new
        {
            activeInstances = health.ActiveInstances,
            runningJobs = health.RunningJobs,
            isHealthy = health.IsHealthy,
            lastHeartbeatUtc = health.LastHeartbeatUtc,
        });
    }

    private static object ToSummaryResponse(DashboardSummaryDto summary) => new
    {
        activeCompanies = summary.ActiveCompanies,
        suspendedCompanies = summary.SuspendedCompanies,
        registeredInvoices = summary.RegisteredInvoices,
        pendingInvoices = summary.PendingInvoices,
        overdueInvoices = summary.OverdueInvoices,
        activeSubscriptions = summary.ActiveSubscriptions,
        activeLicenses = summary.ActiveLicenses,
        activeModules = summary.ActiveModules,
        totalUsers = summary.TotalUsers,
        companiesOverUserQuota = summary.CompaniesOverUserQuota,
        activeIntegrations = summary.ActiveIntegrations,
        eventsDelivered = summary.EventsDelivered,
        eventsPending = summary.EventsPending,
        deadLetterCount = summary.DeadLetterCount,
    };
}
