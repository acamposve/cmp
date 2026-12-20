using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Cmp.Api;

/// <summary>
/// Sondas de salud raíz (Doc 15 §2.3): liveness sin dependencias y readiness con
/// PostgreSQL, Object Storage y Secret Manager. No requieren autenticación y no
/// exponen detalles de infraestructura.
/// </summary>
public static class HealthEndpoints
{
    public const string ReadinessTag = "ready";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", () => Results.Ok(new HealthStatusResponse("Healthy")))
            .WithName("getHealthLive")
            .WithTags("Health")
            .WithSummary("Sonda de vida (liveness) sin dependencias.")
            .AllowAnonymous();

        app.MapGet("/health/ready", async (
            HealthCheckService healthChecks,
            CancellationToken ct) =>
        {
            var report = await healthChecks.CheckHealthAsync(
                registration => registration.Tags.Contains(ReadinessTag), ct);

            return report.Status == HealthStatus.Healthy
                ? Results.Ok(new HealthStatusResponse("Healthy"))
                : Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "service_unavailable",
                    detail: "Una o más dependencias críticas no están disponibles.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "health.unhealthy",
                    });
        })
            .WithName("getHealthReady")
            .WithTags("Health")
            .WithSummary("Sonda de preparación (readiness: PostgreSQL, Object Storage, Secret Manager).")
            .AllowAnonymous();

        // Compatibilidad con el probe previo: /health equivalía a "proceso vivo".
        app.MapGet("/health", () => Results.Ok(new HealthStatusResponse("Healthy")))
            .WithName("getHealthLegacy")
            .WithTags("Health")
            .WithSummary("Alias heredado de la sonda de vida.")
            .AllowAnonymous();

        return app;
    }
}

/// <summary>Estado de salud expuesto por las sondas; sin detalles de infraestructura.</summary>
public sealed record HealthStatusResponse(string Status);
