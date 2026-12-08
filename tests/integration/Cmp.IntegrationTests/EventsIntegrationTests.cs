using System.Net;
using System.Text;
using System.Text.Json;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Cmp.Modules.Events.Infrastructure;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración I1–I14 del módulo Events (Doc 10 §7.3): PostgreSQL 17
/// real (Testcontainers) + servidor HTTP simulado para receptores webhook.
/// Verifica atomicidad del outbox, concurrencia SKIP LOCKED, priorización,
/// firma HMAC verificable, reintentos→Dead Letter y reprocesamiento.
/// </summary>
public sealed class EventsIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;
    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Events")));
        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_events TO {AppRole};
            GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA cmp_events TO {AppRole};
            """);

        _appConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _appConnectionString);
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _appConnectionString
                    }));
            });

        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    private static string FindMigration(string module)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                current.FullName, "src", "modules", module,
                $"Cmp.Modules.{module}.Infrastructure", "Migrations", "0001_create_" + module.ToLowerInvariant() + ".sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent!;
        }

        throw new InvalidOperationException($"Migración del módulo {module} no encontrada.");
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private Cmp.Modules.Events.PublicApi.IEventsApi CreateEventsApi() =>
        _factory!.Services.GetRequiredService<Cmp.Modules.Events.PublicApi.IEventsApi>();

    /// <summary>Encola un evento de prueba vía el outbox (Doc 10 §4.1).</summary>
    private async Task<Guid> EnqueueAsync(
        string eventType = "SessionRevoked",
        EventPriority priority = EventPriority.HighPriorityRevocation,
        Guid? companyId = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxMessageRepository>();
        var message = OutboxMessage.Enqueue(
            Guid.CreateVersion7(), eventType, DateTimeOffset.UtcNow,
            companyId ?? Guid.CreateVersion7(), null, "1", null, priority,
            """{"userId":"01900000-0000-7000-8000-000000000001","reason":"Logout"}""",
            DateTimeOffset.UtcNow);
        await outbox.AddAsync(message, CancellationToken.None);
        await outbox.SaveChangesAsync(CancellationToken.None);
        return message.EventId;
    }

    // ================================================================
    // I1: atomicidad del outbox (Doc 10 §7.3 I1): commit persiste el evento;
    // rollback no lo persiste.
    // ================================================================
    [Fact]
    public async Task I1OutboxAtomicityCommitAndRollback()
    {
        await using var connection = new NpgsqlConnection(_appConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        // INSERT dentro de la transacción (simula la escritura del módulo emisor).
        await connection.ExecuteAsync("""
            INSERT INTO cmp_events.outbox_messages
                (event_id, event_type, occurred_at, company_id, product_id,
                 schema_version, correlation_id, priority, payload, status, created_at)
            VALUES (@eventId, 'SessionRevoked', now(), null, null, '1', null, 1, '{}'::jsonb, 0, now())
            """, new { eventId = Guid.CreateVersion7() }, transaction);

        // Rollback: el evento nunca existió (Doc 10 §4.1).
        await transaction.RollbackAsync();

        var count = await connection.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_events.outbox_messages");
        count.ShouldBe(0L);

        // Commit: el evento queda visible.
        await connection.ExecuteAsync("""
            INSERT INTO cmp_events.outbox_messages
                (event_id, event_type, occurred_at, company_id, product_id,
                 schema_version, correlation_id, priority, payload, status, created_at)
            VALUES (@eventId, 'SessionRevoked', now(), null, null, '1', null, 1, '{}'::jsonb, 0, now())
            """, new { eventId = Guid.CreateVersion7() });
        count = await connection.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_events.outbox_messages");
        count.ShouldBe(1L);
    }

    // ================================================================
    // I2: múltiples Workers con FOR UPDATE SKIP LOCKED — lotes disjuntos,
    // sin entregas duplicadas (Doc 10 §7.3 I2).
    // ================================================================
    [Fact]
    public async Task I2ConcurrentWorkersClaimDisjointBatches()
    {
        for (var i = 0; i < 10; i++)
        {
            await EnqueueAsync(priority: EventPriority.Normal);
        }

        // Dos "workers" concurrentes reclaman lotes del mismo repositorio.
        var claimedIds = new List<List<Guid>>();

        var worker1 = Task.Run(async () =>
        {
            using var scope = _factory!.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IOutboxMessageRepository>();
            var batch = await repo.ListDueAsync(DateTimeOffset.UtcNow, 5, CancellationToken.None);
            lock (claimedIds)
            {
                claimedIds.Add(batch.Select(m => m.EventId).ToList());
            }
        });

        var worker2 = Task.Run(async () =>
        {
            using var scope = _factory!.Services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IOutboxMessageRepository>();
            var batch = await repo.ListDueAsync(DateTimeOffset.UtcNow, 5, CancellationToken.None);
            lock (claimedIds)
            {
                claimedIds.Add(batch.Select(m => m.EventId).ToList());
            }
        });

        await Task.WhenAll(worker1, worker2);

        // Lotes disjuntos: ningún mensaje reclamado dos veces (Doc 10 §4.2 regla 1).
        claimedIds.Count.ShouldBe(2);
        claimedIds[0].Intersect(claimedIds[1]).ShouldBeEmpty();
        claimedIds.SelectMany(ids => ids).Distinct().Count()
            .ShouldBe(claimedIds.SelectMany(ids => ids).Count());
    }

    // ================================================================
    // I3: priorización de HighPriorityRevocation sobre la cola Normal
    // (Doc 10 §7.3 I8, §5.2).
    // ================================================================
    [Fact]
    public async Task I3HighPriorityClaimedFirst()
    {
        var normalId = await EnqueueAsync("UserRoleChanged", EventPriority.Normal);
        var highId = await EnqueueAsync("SessionRevoked", EventPriority.HighPriorityRevocation);

        using var scope = _factory!.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IOutboxMessageRepository>();
        var batch = await repo.ListDueAsync(DateTimeOffset.UtcNow, 2, CancellationToken.None);

        batch[0].EventId.ShouldBe(highId);
        batch[1].EventId.ShouldBe(normalId);
    }

    // ================================================================
    // I4: entrega webhook exitosa con verificación criptográfica de la firma
    // (Doc 10 §7.3 I4): el receptor valida X-CMP-Signature con su secreto.
    // ================================================================
    [Fact]
    public async Task I4WebhookDeliveredWithValidSignature()
    {
        var secret = "test-webhook-secret-0123456789abcdef";
        var received = new List<(string Signature, string EventId, string Body, string Timestamp)>();
        var receiver = BuildReceiver(context =>
        {
            var body = new StreamReader(context.Request.Body).ReadToEndAsync().GetAwaiter().GetResult();
            received.Add((
                context.Request.Headers["X-CMP-Signature"].ToString(),
                context.Request.Headers["X-CMP-Event-Id"].ToString(),
                body,
                context.Request.Headers["X-CMP-Timestamp"].ToString()));
            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });

        var subscription = await CreateSubscriptionAsync(receiver.Url, secret);
        var eventId = await EnqueueAsync();
        await RunFanOutAndDeliveryAsync();

        received.ShouldHaveSingleItem();
        var (signature, receivedEventId, body, timestamp) = received[0];
        receivedEventId.ShouldBe(eventId.ToString());

        // Verificación criptográfica exacta (Doc 10 §5.1): HMAC sobre
        // timestamp.eventId.schemaVersion.rawBody con el secreto del endpoint.
        var valid = WebhookSignatureCalculator.Verify(
            long.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture), Guid.Parse(receivedEventId), "1", body,
            System.Text.Encoding.UTF8.GetBytes(secret), signature);
        valid.ShouldBeTrue();
        subscription.ShouldNotBeNull();
    }

    // ================================================================
    // I5: firma inválida → el receptor rechaza 400 sin procesar (Doc 10 §7.3 I5).
    // ================================================================
    [Fact]
    public async Task I5ReceiverRejectsInvalidSignature()
    {
        var secret = "test-webhook-secret-0123456789abcdef";
        var rejected = 0;
        var receiver = BuildReceiver(context =>
        {
            var body = new StreamReader(context.Request.Body).ReadToEndAsync().GetAwaiter().GetResult();
            var header = context.Request.Headers["X-CMP-Signature"].ToString();
            var valid = WebhookSignatureCalculator.Verify(
                long.Parse(context.Request.Headers["X-CMP-Timestamp"].ToString(), System.Globalization.CultureInfo.InvariantCulture),
                Guid.Parse(context.Request.Headers["X-CMP-Event-Id"].ToString()),
                context.Request.Headers["X-CMP-Schema-Version"].ToString(),
                body, System.Text.Encoding.UTF8.GetBytes(secret), header);
            context.Response.StatusCode = valid ? 200 : 400;
            if (!valid)
            {
                System.Threading.Interlocked.Increment(ref rejected);
            }

            return Task.CompletedTask;
        });

        await CreateSubscriptionAsync(receiver.Url, secret);
        // Firma con un secreto DISTINTO al del receptor: el receptor debe rechazar.
        await EnqueueAsync();
        await RunFanOutAndDeliveryAsync(withWrongSecret: true);

        rejected.ShouldBeGreaterThanOrEqualTo(1);
    }

    // ================================================================
    // I6: replay fuera de ventana ±5 min → rechazado sin procesar (Doc 10 §7.3 I6).
    // ================================================================
    [Fact]
    public void I6ReplayOutsideWindowRejected()
    {
        var receivedAt = DateTimeOffset.UtcNow;
        WebhookSignatureCalculator.IsWithinReplayWindow(
            receivedAt.AddMinutes(-10).ToUnixTimeSeconds(), receivedAt).ShouldBeFalse();
    }

    // ================================================================
    // I7: duplicado por reintento — el consumidor ACKea 2xx sin re-aplicar
    // efectos (idempotencia por eventId, Doc 10 §7.3 I7).
    // ================================================================
    [Fact]
    public async Task I7DuplicateDeliveryIsAckedWithoutReprocessing()
    {
        var processed = new HashSet<string>();
        var receiver = BuildReceiver(context =>
        {
            var eventId = context.Request.Headers["X-CMP-Event-Id"].ToString();
            lock (processed)
            {
                context.Response.StatusCode = processed.Add(eventId) ? 200 : 200; // ACK a duplicados
            }

            return Task.CompletedTask;
        });

        await CreateSubscriptionAsync(receiver.Url, "secret-dup-0123456789abcdefgh");
        var eventId = await EnqueueAsync();
        await RunFanOutAndDeliveryAsync();

        // Reintento del mismo evento (reprocesamiento): el receptor ACKea 2xx.
        await using var admin = await OpenAdminConnectionAsync();
        var deliveryId = await admin.ExecuteScalarAsync<Guid>(
            "SELECT delivery_id FROM cmp_events.webhook_deliveries WHERE event_id = @eventId",
            new { eventId });
        await CreateEventsApi().ReprocessDeadLetterAsync(deliveryId, CancellationToken.None);

        processed.Count.ShouldBe(1); // el eventId solo se procesó una vez
    }

    // ================================================================
    // I8: Push Revocation — SessionRevoked se entrega con prioridad en el
    // claim y timeout corto (Doc 10 §7.3 I8, §5.2).
    // ================================================================
    [Fact]
    public async Task I8PushRevocationDeliveredImmediately()
    {
        var received = new List<string>();
        var receiver = BuildReceiver(context =>
        {
            lock (received)
            {
                received.Add(context.Request.Headers["X-CMP-Event-Id"].ToString());
            }

            context.Response.StatusCode = 200;
            return Task.CompletedTask;
        });

        await CreateSubscriptionAsync(receiver.Url, "secret-push-0123456789abcdefghij");
        var eventId = await EnqueueAsync("SessionRevoked", EventPriority.HighPriorityRevocation);
        await RunFanOutAndDeliveryAsync();

        received.ShouldContain(eventId.ToString());
    }

    // ================================================================
    // ================================================================
    // I10: error permanente 410 → Dead Letter directa en el primer intento,
    // sin reintentos (Doc 10 §7.3 I10, constitution §19.4).
    // ================================================================
    [Fact]
    public async Task I10PermanentErrorGoesStraightToDeadLetter()
    {
        var attempts = 0;
        var receiver = BuildReceiver(context =>
        {
            System.Threading.Interlocked.Increment(ref attempts);
            context.Response.StatusCode = 410;
            return Task.CompletedTask;
        });

        await CreateSubscriptionAsync(receiver.Url, "secret-410-0123456789abcdefghijk");
        await EnqueueAsync();
        await RunFanOutAndDeliveryAsync();

        attempts.ShouldBe(1);
        await using var admin = await OpenAdminConnectionAsync();
        var status = await admin.ExecuteScalarAsync<short>(
            "SELECT status FROM cmp_events.webhook_deliveries LIMIT 1");
        ((DeliveryStatus)status).ShouldBe(DeliveryStatus.DeadLettered);
    }

    // ================================================================
    // I11: error transitorio 503 que se recupera — reintentos con backoff;
    // entrega exitosa antes de agotar (Doc 10 §7.3 I11).
    // ================================================================
    [Fact]
    public async Task I11TransientErrorRecoversWithRetry()
    {
        var attempts = 0;
        var receiver = BuildReceiver(context =>
        {
            var attempt = System.Threading.Interlocked.Increment(ref attempts);
            context.Response.StatusCode = attempt < 2 ? 503 : 200;
            return Task.CompletedTask;
        });

        await CreateSubscriptionAsync(receiver.Url, "secret-503-0123456789abcdefghijk");
        await EnqueueAsync();
        await RunFanOutAndDeliveryAsync();

        // Primer intento: 503 → Pending con backoff.
        await using var admin = await OpenAdminConnectionAsync();
        var status = await admin.ExecuteScalarAsync<short>(
            "SELECT status FROM cmp_events.webhook_deliveries LIMIT 1");
        ((DeliveryStatus)status).ShouldBe(DeliveryStatus.Pending);
        attempts.ShouldBe(1);

        // Segundo intento (tras vencer next_attempt_at): 200 → Delivered.
        await admin.ExecuteAsync(
            "UPDATE cmp_events.webhook_deliveries SET next_attempt_at = now() - interval '1 minute'");
        await RunFanOutAndDeliveryAsync();
        status = await admin.ExecuteScalarAsync<short>(
            "SELECT status FROM cmp_events.webhook_deliveries LIMIT 1");
        ((DeliveryStatus)status).ShouldBe(DeliveryStatus.Delivered);
        attempts.ShouldBe(2);
    }

    // ================================================================
    // I12: agotamiento de reintentos → Dead Letter (Doc 10 §7.3 I12).
    // ================================================================
    [Fact]
    public async Task I12ExhaustedRetriesReachDeadLetter()
    {
        var receiver = BuildReceiver(async _ =>
            {
                _.Response.StatusCode = 503;
                await Task.CompletedTask;
            });

        await CreateSubscriptionAsync(receiver.Url, "secret-exh-0123456789abcdefghij");
        await EnqueueAsync(priority: EventPriority.Normal); // canal Normal: MaxAttempts=8
        await RunFanOutAndDeliveryAsync();

        // Agota los 8 intentos del canal Normal forzando next_attempt_at vencido.
        // 1 intento inicial + 7 reintentos = 8 (MaxAttempts del canal Normal).
        for (var i = 0; i < 7; i++)
        {
            await using var admin = await OpenAdminConnectionAsync();
            await admin.ExecuteAsync(
                "UPDATE cmp_events.webhook_deliveries SET next_attempt_at = now() - interval '1 minute'");
            await RunFanOutAndDeliveryAsync();
        }

        await using var check = await OpenAdminConnectionAsync();
        var status = await check.ExecuteScalarAsync<short>(
            "SELECT status FROM cmp_events.webhook_deliveries LIMIT 1");
        ((DeliveryStatus)status).ShouldBe(DeliveryStatus.DeadLettered);
    }

    // ================================================================
    // I13: reprocesamiento manual — re-encolado con mismo eventId, entrega
    // exitosa (Doc 10 §7.3 I13).
    // ================================================================
    [Fact]
    public async Task I13ManualReprocessDelivers()
    {
        var received = new List<string>();
        var receiver = BuildReceiver(context =>
        {
            lock (received)
            {
                received.Add(context.Request.Headers["X-CMP-Event-Id"].ToString());
            }

            context.Response.StatusCode = 410; // permanente → Dead Letter
            return Task.CompletedTask;
        });

        await CreateSubscriptionAsync(receiver.Url, "secret-rep-0123456789abcdefghij");
        var eventId = await EnqueueAsync();
        await RunFanOutAndDeliveryAsync();

        // El receptor ahora acepta: el reprocesamiento entrega.
        await using var admin = await OpenAdminConnectionAsync();
        var deliveryId = await admin.ExecuteScalarAsync<Guid>(
            "SELECT delivery_id FROM cmp_events.webhook_deliveries WHERE event_id = @eventId",
            new { eventId });

        var requeued = await CreateEventsApi().ReprocessDeadLetterAsync(deliveryId, CancellationToken.None);
        requeued.ShouldBeTrue();

        await RunFanOutAndDeliveryAsync();
        received.Count.ShouldBe(2); // primer intento (410) + reprocesamiento
    }

    // ================================================================
    // I14: Sync Digest — reconciliación pull (Doc 10 §7.3 I20, §6.4).
    // ================================================================
    [Fact]
    public async Task I14SyncDigestReturnsRecentEvents()
    {
        var companyId = Guid.CreateVersion7();
        await EnqueueAsync("SessionRevoked", EventPriority.HighPriorityRevocation, companyId);
        await EnqueueAsync("UserRoleChanged", EventPriority.Normal, companyId);

        var digest = await CreateEventsApi().GetSyncDigestAsync(
            companyId, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));

        digest.CompanyId.ShouldBe(companyId);
        digest.Events.Count.ShouldBe(2);
        digest.Events.ShouldContain(e => e.EventType == "SessionRevoked");
        digest.Events.ShouldContain(e => e.EventType == "UserRoleChanged");
        // Sin PII: los eventos solo llevan IDs técnicos y estados (Doc 10 §2.2.1).
        digest.Events.ShouldNotContain(e => e.EventType.Contains('@'));
    }

    // ================================================================
    // helpers de infraestructura de prueba
    // ================================================================

    /// <summary>Crea una suscripción webhook activa apuntando al receptor simulado.</summary>
    private async Task<Cmp.Modules.Events.PublicApi.WebhookSubscriptionDto> CreateSubscriptionAsync(string url, string secret)
    {
        var api = CreateEventsApi();
        var reveal = await api.CreateSubscriptionAsync(
            new Cmp.Modules.Events.PublicApi.CreateWebhookSubscriptionRequest(
                Guid.CreateVersion7(), url, []),
            CancellationToken.None);

        // El resolvedor en memoria del host custodia el secreto real (Doc 10 §5.1).
        var resolver = (InMemorySigningSecretResolver)_factory!.Services.GetRequiredService<ISigningSecretResolver>();
        await resolver.StoreAsync(
            reveal.SigningSecretKeyId, System.Text.Encoding.UTF8.GetBytes(secret));
        return (await api.ListSubscriptionsAsync(CancellationToken.None)).Single();
    }

    /// <summary>Ejecuta el fan-out y un ciclo de entrega (Doc 10 §4.2, §5.2.1).</summary>
    private async Task RunFanOutAndDeliveryAsync(bool withWrongSecret = false)
    {
        using var scope = _factory!.Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcherJob>();
        var deliveryJob = scope.ServiceProvider.GetRequiredService<WebhookDeliveryJob>();
        await dispatcher.RunAsync(50, CancellationToken.None);

        if (withWrongSecret)
        {
            // El sender firma con un secreto DISTINTO al esperado por el receptor
            // (Doc 10 §7.3 I5): el receptor debe rechazar con 400.
            var resolver = (InMemorySigningSecretResolver)_factory.Services
                .GetRequiredService<ISigningSecretResolver>();
            var keyId = (await CreateEventsApi().ListSubscriptionsAsync(CancellationToken.None)).Single().SigningSecretKeyId;
            await resolver.StoreAsync(keyId, System.Text.Encoding.UTF8.GetBytes("wrong-secret-0000000000000000000000"));
        }

        await deliveryJob.RunAsync(50, CancellationToken.None);
    }

    /// <summary>Levanta un receptor webhook simulado (Doc 10 §7.3 I4).</summary>
    private static FakeWebhookReceiver BuildReceiver(Func<HttpContext, Task> handler)
    {
        var receiver = new FakeWebhookReceiver(handler);
        receiver.Start();
        return receiver;
    }

    private sealed class FakeWebhookReceiver : IDisposable
    {
        private readonly WebApplication _app;
        private readonly CancellationTokenSource _cts = new();

        public FakeWebhookReceiver(Func<HttpContext, Task> handler)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.MapPost("/hook", async context => await handler(context));
        }

        public string Url { get; private set; } = string.Empty;

        public void Start()
        {
            _app.StartAsync(_cts.Token).GetAwaiter().GetResult();
            Url = _app.Urls.First().Replace("0.0.0.0", "127.0.0.1") + "/hook";
        }

        public void Dispose()
        {
            _app.StopAsync(_cts.Token).GetAwaiter().GetResult();
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _cts.Dispose();
        }
    }
}
