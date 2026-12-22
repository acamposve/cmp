using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Administration.Infrastructure;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.Infrastructure;
using Cmp.Modules.BillingDocuments.Infrastructure;
using Cmp.Modules.Companies.Infrastructure;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Infrastructure;
using Cmp.Modules.Identity.Infrastructure;
using Cmp.Modules.Integrations.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Licenses.Infrastructure;
using Cmp.Modules.Notifications.Infrastructure;
using Cmp.Modules.Privacy.Infrastructure;
using Cmp.Modules.Products.Infrastructure;
using Cmp.Modules.SecurityIncidents.Infrastructure;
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
builder.Services.AddSingleton(TimeProvider.System);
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
builder.Services.AddDbContext<CompaniesDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<BillingDocumentsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<ProductsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<IntegrationsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
builder.Services.AddDbContext<PrivacyDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));

// W4-T4 (Doc 15 §5.1): entrega de notificaciones transaccionales y operativas.
builder.Services.AddDbContext<NotificationsDbContext>((sp, options) =>
    options.UseNpgsql(connectionString).AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));

builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AuditDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<EventsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<SubscriptionsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<LicensesDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<CompaniesDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<BillingDocumentsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<ProductsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<IntegrationsDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<PrivacyDbContext>());
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<NotificationsDbContext>());

builder.Services.AddAuditModule();
// AuditApi (consumido por el puerto IAuditRecorder) resuelve IMediator para
// registrar y verificar la cadena; el Worker necesita el mediador y los handlers
// de auditoría para que los jobs existentes y los consumidores de mora auditen.
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Cmp.Modules.Audit.Application.AuditChainVerificationJob>();
});
builder.Services.AddEventsModule();
builder.Services.AddSubscriptionsModule();
builder.Services.AddLicensesModule();
builder.Services.AddProductsModule();
builder.Services.AddCompaniesModule();
builder.Services.AddBillingDocumentsModule();
builder.Services.AddIntegrationsModule();
builder.Services.AddPrivacyModule();
builder.Services.AddSecurityIncidentsModule();

// W4-T4 (Doc 15 §5.1): módulo Notifications — entrega de notificaciones vía
// IEmailDeliveryPort (log estructurado por defecto) y latido al dashboard.
builder.Services.AddNotificationsModule();
builder.Services.AddAdministrationModule();

// W3-T6: pepper HMAC M2M sobre el Secret Manager de Identity (Doc 09 §3.2).
builder.Services.AddSingleton<Cmp.Modules.Integrations.Infrastructure.IM2mPepperProvider,
    Cmp.Worker.WorkerM2mPepperProvider>();
builder.Services.AddSingleton<Cmp.Modules.Integrations.Infrastructure.HmacM2mSecretHasher>();
builder.Services.AddSingleton<Cmp.Modules.Integrations.Application.IM2mSecretHasher>(sp =>
    sp.GetRequiredService<Cmp.Modules.Integrations.Infrastructure.HmacM2mSecretHasher>());

// El Worker resuelve el módulo Licenses para la evaluación comercial. El puerto
// de firma de leases (ILeaseSigningKeyProvider) es una dependencia de construcción
// de ILicensesApi; el Worker no emite leases, pero mantiene el adaptador real
// sobre el Secret Manager de Identity.
builder.Services.AddSingleton<ISecretVault, InMemorySecretVault>();
builder.Services.AddSingleton<ILeaseSigningKeyProvider, Cmp.Worker.WorkerLeaseSigningKeyProvider>();
builder.Services.AddHttpClient<IWebhookHttpSender, WebhookHttpSender>();

// W3-T5: consumo interno de los eventos del Outbox (Doc 08 §5-7, Doc 10 §4.3).
// El handler de umbral/regularización traduce eventos en comandos de Companies y
// Licenses; el handler de facturas re-evalúa el estado comercial bajo demanda.
builder.Services.AddScoped<IEventBus, InMemoryEventBus>();
builder.Services.AddScoped<Cmp.Worker.CompanyDelinquencyEventConsumer>();
builder.Services.AddScoped<IEventHandler<IntegrationEventEnvelope>>(
    sp => sp.GetRequiredService<Cmp.Worker.CompanyDelinquencyEventConsumer>());
builder.Services.AddScoped<Cmp.Worker.InvoicePaidLicenseConsumer>();
builder.Services.AddScoped<IEventHandler<IntegrationEventEnvelope>>(
    sp => sp.GetRequiredService<Cmp.Worker.InvoicePaidLicenseConsumer>());
builder.Services.AddScoped<Cmp.Worker.InvoiceVoidedCoverageGapConsumer>();
builder.Services.AddScoped<IEventHandler<IntegrationEventEnvelope>>(
    sp => sp.GetRequiredService<Cmp.Worker.InvoiceVoidedCoverageGapConsumer>());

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

// W3-T5 (Doc 08 §5.3): evaluación horaria del estado comercial; los eventos de
// factura disparan además la evaluación bajo demanda desde el Outbox.
builder.Services.AddHostedService<Cmp.Worker.CommercialStatusMaintenanceService>();

// W3-T6 (Doc 09 §3.3): purga del secreto anterior al vencer la ventana de
// coexistencia y expiración de credenciales M2M vencidas.
builder.Services.AddHostedService<Cmp.Worker.CredentialRotationMaintenanceService>();

// W4-T1 (Doc 13 §2.3 regla 2, constitution §19.3): PrivacySlaJob — alertas de
// solicitudes de titulares al 75 % del plazo y vencidas.
builder.Services.AddHostedService<Cmp.Worker.PrivacySlaMaintenanceService>();

// W4-T2 (Doc 13 §4.3 regla 4): re-verificación diaria de irrecuperabilidad —
// los titulares con shredding ejecutado siguen con claves inexistentes.
builder.Services.AddHostedService<Cmp.Worker.CryptoShreddingVerificationMaintenanceService>();

// W4-T3 (Doc 14 §3.3-3.4): pipeline de detección de anomalías — evalúa umbrales
// por señal y aplica contención acotada (jamás suspende empresas, constitution §18.4).
builder.Services.AddHostedService<Cmp.Worker.AnomalyDetectionMaintenanceService>();

// W4-T4 (Doc 15 §5.1 regla 5): entrega de notificaciones pendientes (máx. 5
// intentos → Dead Letter) y latido del Worker para el dashboard (Doc 15 §2.3).
builder.Services.AddHostedService<Cmp.Worker.NotificationDeliveryMaintenanceService>();

// W4-T3 (Doc 14 §4.4, constitution §18.1): purga 90d de señales de detección;
// los incidentes son permanentes.
builder.Services.AddHostedService<Cmp.Worker.SecurityLogRetentionMaintenanceService>();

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
                    var tenantAccessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
                    tenantAccessor.SetContext(new TenantContext(
                        null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
                    try
                    {
                        var job = scope.ServiceProvider.GetRequiredService<OutboxDispatcherJob>();
                        await job.RunAsync(BatchSize, stoppingToken);
                    }
                    finally
                    {
                        tenantAccessor.SetContext(TenantContext.Empty);
                    }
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

    /// <summary>
    /// PrivacySlaJob (W4-T1, Doc 13 §2.3 regla 2, constitution §19.3): alerta las
    /// solicitudes de titulares próximas a vencer (75 % del plazo) y vencidas.
    /// Se ejecuta al arranque y luego cada hora.
    /// </summary>
    public sealed partial class PrivacySlaMaintenanceService(
        IServiceScopeFactory scopeFactory,
        ILogger<PrivacySlaMaintenanceService> logger) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Privacy SLA cycle failed; retrying next interval.")]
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
                        var job = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Privacy.Application.PrivacySlaJob>();
                        await job.CollectAlertsAsync(stoppingToken);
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

    /// <summary>
    /// CryptoShreddingVerificationJob (W4-T2, Doc 13 §4.3 regla 4): re-verificación
    /// diaria de irrecuperabilidad — cada titular con shredding ejecutado debe seguir
    /// reportando claves inexistentes en Identity; ante deriva, alerta crítica.
    /// </summary>
    public sealed partial class CryptoShreddingVerificationMaintenanceService(
        IServiceScopeFactory scopeFactory,
        ILogger<CryptoShreddingVerificationMaintenanceService> logger) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Crypto-shredding verification cycle failed; retrying next interval.")]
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
                        var job = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Privacy.Application.CryptoShreddingVerificationJob>();
                        await job.VerifyRecentExecutionsAsync(ct: stoppingToken);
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

    /// <summary>
    /// Pipeline de detección de anomalías (W4-T3, Doc 14 §3.3-3.4): evalúa los
    /// umbrales por señal cada minuto y abre incidentes con contención acotada.
    /// </summary>
    public sealed partial class AnomalyDetectionMaintenanceService(
        IServiceScopeFactory scopeFactory,
        ILogger<AnomalyDetectionMaintenanceService> logger) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Anomaly detection cycle failed; retrying next interval.")]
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
                        var detection = scope.ServiceProvider.GetRequiredService<Cmp.Modules.SecurityIncidents.Application.AnomalyDetectionService>();
                        var opened = await detection.EvaluateAsync(stoppingToken);
                        if (opened > 0)
                        {
                            LogIncidentsOpened(logger, opened);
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

                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }

        [LoggerMessage(Level = LogLevel.Information,
            Message = "Detección de anomalías: {Count} incidente(s) abierto(s).")]
        private static partial void LogIncidentsOpened(ILogger logger, int count);
    }

    /// <summary>
    /// Retención de seguridad (W4-T3, Doc 14 §4.4, constitution §18.1): purga las
    /// señales de detección con más de 90 días; los incidentes son permanentes.
    /// </summary>
    public sealed partial class SecurityLogRetentionMaintenanceService(
        IServiceScopeFactory scopeFactory,
        ILogger<SecurityLogRetentionMaintenanceService> logger) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

        [LoggerMessage(Level = LogLevel.Error,
            Message = "Security log retention cycle failed; retrying next interval.")]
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
                        var job = scope.ServiceProvider.GetRequiredService<Cmp.Modules.SecurityIncidents.Application.SecurityLogRetentionJob>();
                        await job.PurgeExpiredSignalsAsync(stoppingToken);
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
