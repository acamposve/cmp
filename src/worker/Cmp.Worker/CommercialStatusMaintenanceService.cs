using Cmp.Modules.BillingDocuments.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cmp.Worker;

/// <summary>
/// Evaluación horaria del estado comercial (Doc 08 §5.3). El job también se
/// ejecuta bajo demanda cuando el dispatcher del Outbox entrega eventos de factura.
/// </summary>
public sealed partial class CommercialStatusMaintenanceService(
    IServiceScopeFactory scopeFactory,
    ILogger<CommercialStatusMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Commercial status evaluation cycle failed; retrying next interval.")]
    private partial void LogCycleFailed(Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastRun = DateTimeOffset.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            if (DateTimeOffset.UtcNow - lastRun >= Interval)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var job = scope.ServiceProvider.GetRequiredService<CommercialStatusEvaluationJob>();
                    await job.RunHourlyAsync(stoppingToken);
                    lastRun = DateTimeOffset.UtcNow;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogCycleFailed(ex);
                }
            }

            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
