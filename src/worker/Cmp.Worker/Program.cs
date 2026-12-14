using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);

// W0-T1: host de composición sin lógica de negocio. Los jobs programados se
// registran aquí conforme entran en implementación (W2-T2, W2-T3, W3-T3).
builder.Services.AddAuditModule();

// W2-T2 (Doc 11 §4.3): particiones mensuales al arranque + verificación de la
// cadena criptográfica (incremental cada 6 h, completa semanal) en el Worker.
builder.Services.AddHostedService<Cmp.Worker.AuditChainMaintenanceService>();

var app = builder.Build();
app.Run();

namespace Cmp.Worker
{
    /// <summary>
    /// Mantenimiento de la cadena de auditoría (Doc 11 §4.3): garantiza las
    /// particiones mensuales al arranque y ejecuta la verificación incremental
    /// cada 6 horas y la completa semanal. Ante cadena rota, el job registra el
    /// incidente crítico y la purga por retención queda bloqueada (§6.2).
    /// </summary>
    public sealed partial class AuditChainMaintenanceService(
        AuditPartitionManager partitionManager,
        AuditChainVerificationJob verificationJob,
        ILogger<AuditChainMaintenanceService> logger) : BackgroundService
    {
        private static readonly TimeSpan IncrementalInterval = TimeSpan.FromHours(6);
        private static readonly TimeSpan FullVerificationInterval = TimeSpan.FromDays(7);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Audit chain verification cycle failed; retrying next interval.")]
        private partial void LogCycleFailed(Exception exception);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Particiones del mes actual + 3 siguientes (Doc 11 §2.2).
            await partitionManager.EnsurePartitionsAsync(stoppingToken);

            var lastFullVerification = DateTimeOffset.MinValue;
            var lastIncremental = DateTimeOffset.MinValue;

            while (!stoppingToken.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                var isFullDue = now - lastFullVerification >= FullVerificationInterval;
                var isIncrementalDue = now - lastIncremental >= IncrementalInterval;

                if (isFullDue || isIncrementalDue)
                {
                    try
                    {
                        var currentMonth = DateOnly.FromDateTime(now.UtcDateTime);
                        // Incremental: ventana desde el último checkpoint (aprox.
                        // el mes en curso); completa: últimos 12 meses (Doc 11 §4.3 regla 1).
                        var fromMonth = isFullDue ? currentMonth.AddMonths(-12) : currentMonth;
                        await verificationJob.VerifyAsync(fromMonth, currentMonth, stoppingToken);

                        if (isFullDue)
                        {
                            lastFullVerification = now;
                        }
                        lastIncremental = now;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        // El fallo del job no detiene el Worker; el siguiente ciclo reintenta.
                        LogCycleFailed(ex);
                    }
                }

                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }
    }
}
