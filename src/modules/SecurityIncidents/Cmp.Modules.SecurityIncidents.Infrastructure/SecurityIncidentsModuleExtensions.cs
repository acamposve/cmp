using Cmp.BuildingBlocks.Application;
using Cmp.Modules.SecurityIncidents.Application;
using Cmp.Modules.SecurityIncidents.Domain;
using Cmp.Modules.SecurityIncidents.Infrastructure;
using Cmp.Modules.SecurityIncidents.PublicApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.SecurityIncidents.Infrastructure;

/// <summary>
/// Registro DI del módulo SecurityIncidents (Doc 14 §5). El host (Cmp.Api/Worker)
/// configura el DbContext con TenantSessionInterceptor y llama a AddSecurityIncidentsModule;
/// los puertos de notificación y contención se registran aparte (adaptadores del host).
/// </summary>
public static class SecurityIncidentsModuleExtensions
{
    public static IServiceCollection AddSecurityIncidentsModule(this IServiceCollection services)
    {
        services.AddScoped<SecurityIncidentsDbContext>();
        services.AddScoped<ISecurityIncidentRepository, SecurityIncidentRepository>();
        services.AddScoped<IDetectionSignalRepository, DetectionSignalRepository>();
        services.AddScoped<SecurityIncidentService>();

        // La contención es opcional (IContainmentPort?) y ningún host la implementa
        // todavía. El contenedor ignora la anotación de nulabilidad, así que sin esta
        // fábrica el servicio no se puede construir y el host no arranca en Development.
        services.AddScoped(sp => new AnomalyDetectionService(
            sp.GetRequiredService<IDetectionSignalRepository>(),
            sp.GetRequiredService<ISecurityIncidentRepository>(),
            sp.GetRequiredService<ISecurityNotificationPort>(),
            sp.GetService<IContainmentPort>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<AnomalyDetectionService>>()));
        services.AddScoped<SecurityLogRetentionJob>();
        services.AddScoped<ISecurityIncidentsApi, SecurityIncidentsApi>();

        // Puerto de notificación por defecto: log estructurado (la entrega real a
        // CMP Admin llega con el módulo Notifications en W4-T4, Doc 15 §5).
        services.AddSingleton<ISecurityNotificationPort, LogSecurityNotificationPort>();

        return services;
    }
}

/// <summary>
/// Notificación de incidentes críticos vía log estructurado (Doc 14 §4.2 regla 2).
/// Sustituto temporal hasta que Notifications (W4-T4) provea el canal Outbox.
/// </summary>
public sealed partial class LogSecurityNotificationPort(ILogger<LogSecurityNotificationPort> logger) : ISecurityNotificationPort
{
    public Task NotifyCriticalIncidentAsync(SecurityIncident incident, CancellationToken ct = default)
    {
        // El enum se pasa directo: el LoggerMessage source-generator solo llama a
        // ToString() si el nivel está habilitado (CA1873).
        LogCriticalIncident(logger, incident.Id.Value, incident.Title, incident.Source);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Critical,
        Message = "INCIDENTE CRÍTICO {IncidentId}: {Title} (origen {Source}). Notificación a CMP Admin pendiente de canal Outbox (W4-T4).")]
    private static partial void LogCriticalIncident(ILogger logger, Guid incidentId, string title, IncidentSource source);
}
