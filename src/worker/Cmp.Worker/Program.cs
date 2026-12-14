using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.Infrastructure;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Infrastructure;
using Cmp.Modules.Subscriptions.Application;
using Cmp.Modules.Subscriptions.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = Host.CreateApplicationBuilder(args);

// W0-T1: host de composición sin lógica de negocio. Los jobs programados se
// registran aquí conforme entran en implementación (W2-T2, W2-T3, W3-T3).
var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Host=localhost;Database=cmp;Username=cmp_worker;Password=cmp_local_dev";

builder.Services.AddSingleton<ITenantContextAccessor, AsyncLocalTenantContextAccessor>();
builder.Services.AddSingleton<TenantSessionInterceptor>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton(new NpgsqlDataSourceBuilder(connectionString).Build());
builder.Services.AddScoped<IOutboxWriter, OutboxWriter>();
builder.Services.AddScoped<IUnitOfWork, EfUnitOfWork>();

builder.Services.AddDbContext<AuditDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<EventsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<SubscriptionsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<LicensesDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));

builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AuditDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<EventsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<SubscriptionsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<LicensesDbContext>());

builder.Services.AddAuditModule();
builder.Services.AddEventsModule();
builder.Services.AddSubscriptionsModule();
builder.Services.AddLicensesModule();
builder.Services.AddHttpClient<IWebhookHttpSender, WebhookHttpSender>();

// W2-T2 (Doc 11 §4.3): particiones mensuales al arranque + verificación de la
// cadena criptográfica (incremental cada 6 h, completa semanal) en el Worker.
builder.Services.AddHostedService<Cmp.Worker.AuditChainMaintenanceService>();

// W3-T3 (constitution §11.5, ADR-0004): el Worker procesa el Transactional
// Outbox en producción (fan-out de webhooks, Doc 10 §4.2).
builder.Services.AddHostedService<Cmp.Worker.OutboxDispatcherService>();
builder.Services.AddHostedService<Cmp.Worker.WebhookDeliveryMaintenanceService>();

// W3-T3 (Doc 07 §3): ciclo de vida diario de suscripciones y licencias
// (renovación anticipada 15 días, gracia configurable, corte por expiración).
builder.Services.AddHostedService<Cmp.Worker.SubscriptionLifecycleMaintenanceService>();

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

    /// <summary>
    /// Dispatcher del Transactional Outbox (constitution §11.5, ADR-0004, Doc 10
    /// §4.2): consume cmp_events.outbox_messages con FOR UPDATE SKIP LOCKED y
    /// genera las entregas webhook por suscripción. Ciclo continuo con lote fijo.
    /// </summary>
    public sealed partial class OutboxDispatcherService(
        IServiceScopeFactory scopeFactory,
        ILogger<OutboxDispatcherService> logger) : BackgroundService
    {
        private const int BatchSize = 100;
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Outbox dispatch cycle failed; retrying next interval.")]
        private partial void LogCycleFailed(Exception exception);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // El dispatcher es scoped (repositorios con scope); se crea un scope
            // por ciclo como en una petición real (Doc 01 §4.4).
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var job = scope.ServiceProvider.GetRequiredService<OutboxDispatcherJob>();
                    await job.RunAsync(BatchSize, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogCycleFailed(ex);
                }

                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    /// <summary>
    /// Entrega las ramas webhook creadas por el dispatcher del outbox. Ejecuta
    /// reintentos y clasificación Dead Letter mediante <see cref="WebhookDeliveryJob"/>.
    /// </summary>
    public sealed partial class WebhookDeliveryMaintenanceService(
        IServiceScopeFactory scopeFactory,
        ILogger<WebhookDeliveryMaintenanceService> logger) : BackgroundService
    {
        private const int BatchSize = 100;
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Webhook delivery cycle failed; retrying next interval.")]
        private partial void LogCycleFailed(Exception exception);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var job = scope.ServiceProvider.GetRequiredService<WebhookDeliveryJob>();
                    await job.RunAsync(BatchSize, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogCycleFailed(ex);
                }

                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    /// <summary>
    /// Ciclo de vida diario de suscripciones y licencias (Doc 07 §3): ejecuta el
    /// ciclo de suscripciones (renovación anticipada, gracia, expiración) y, para
    /// cada suscripción expirada, dispara el corte de licencias con Push
    /// Revocation. Se ejecuta al arranque y luego cada 24 horas.
    /// </summary>
    public sealed partial class SubscriptionLifecycleMaintenanceService(
        IServiceScopeFactory scopeFactory,
        ILogger<SubscriptionLifecycleMaintenanceService> logger) : BackgroundService
    {
        [LoggerMessage(Level = LogLevel.Error,
            Message = "Subscription lifecycle cycle failed; retrying next interval.")]
        private partial void LogCycleFailed(Exception exception);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var lastRun = DateTimeOffset.MinValue;

            while (!stoppingToken.IsCancellationRequested)
            {
                if (DateTimeOffset.UtcNow - lastRun >= TimeSpan.FromHours(24))
                {
                    try
                    {
                        using var scope = scopeFactory.CreateScope();
                        var subscriptionsJob = scope.ServiceProvider.GetRequiredService<SubscriptionLifecycleJob>();
                        var licenseJob = scope.ServiceProvider.GetRequiredService<LicenseExpirationJob>();

                        // Ciclo de suscripciones (Doc 07 §3.2 pasos 1-3) y corte de
                        // licencias por cada expiración (Push Revocation, §11.8).
                        var run = await subscriptionsJob.RunDailyCycleAsync(stoppingToken);
                        foreach (var expiredId in run.ExpiredSubscriptionIds)
                        {
                            await licenseJob.ExpireForSubscriptionAsync(expiredId, stoppingToken);
                        }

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
}
