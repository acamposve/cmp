using Cmp.Modules.Integrations.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cmp.Worker;

/// <summary>
/// CredentialRotationSweeper hospedado (Doc 09 §3.3 regla 2, constitution §11.5):
/// ciclo horario que purga el secreto anterior al vencer la ventana de
/// coexistencia y marca Expired las credenciales vencidas.
/// </summary>
public sealed partial class CredentialRotationMaintenanceService(
    IServiceScopeFactory scopeFactory,
    ILogger<CredentialRotationMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Credential rotation sweep cycle failed; retrying next interval.")]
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
                    var sweeper = scope.ServiceProvider.GetRequiredService<CredentialRotationSweeper>();
                    await sweeper.RunAsync(stoppingToken);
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
