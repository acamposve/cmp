using Cmp.Modules.Administration.Application;
using Cmp.Modules.Notifications.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cmp.Worker;

/// <summary>
/// Entrega de notificaciones hospedada (Doc 15 §5.1 regla 5): ciclo por minuto que
/// entrega las notificaciones pendientes vía IEmailDeliveryPort y aplica la
/// política de reintentos (máx. 5 intentos → Dead Letter, jamás descartadas en
/// silencio). Además reporta el latido del Worker al dashboard (Doc 15 §2.3).
/// </summary>
public sealed partial class NotificationDeliveryMaintenanceService(
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationDeliveryMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Notification delivery cycle failed; retrying next interval.")]
    private partial void LogCycleFailed(Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Latido inicial: el dashboard muestra la instancia activa (prueba I24).
        ReportHeartbeat();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<NotificationService>();
                await service.DeliverPendingAsync(limit: 50, stoppingToken);

                ReportHeartbeat();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogCycleFailed(ex);
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private void ReportHeartbeat()
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var registry = scope.ServiceProvider.GetRequiredService<WorkerHeartbeatRegistry>();
            registry.RecordHeartbeat(WorkerInstanceId);
        }
        catch (Exception ex)
        {
            LogCycleFailed(ex);
        }
    }

    /// <summary>Identidad estable de esta instancia del Worker (Doc 15 §2.3).</summary>
    private static readonly Guid WorkerInstanceId = Guid.CreateVersion7();
}
