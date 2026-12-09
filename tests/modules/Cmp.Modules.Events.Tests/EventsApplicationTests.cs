using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Events.Application;
using Cmp.Modules.Events.Domain;
using Cmp.Modules.Events.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Events.Tests;

/// <summary>
/// Pruebas unitarias de Application (Doc 10 §7.1, §7.3): gestión de suscripciones,
/// Dead Letter (individual y batch), sync digest y jobs de fan-out/entrega.
/// </summary>
public class EventsApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly IOutboxMessageRepository _outboxMessages = Substitute.For<IOutboxMessageRepository>();
    private readonly IWebhookSubscriptionRepository _subscriptions = Substitute.For<IWebhookSubscriptionRepository>();
    private readonly IWebhookDeliveryRepository _deliveries = Substitute.For<IWebhookDeliveryRepository>();
    private readonly ISigningSecretResolver _secrets = Substitute.For<ISigningSecretResolver>();
    private readonly IWebhookHttpSender _httpSender = Substitute.For<IWebhookHttpSender>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();

    public EventsApplicationTests()
    {
        _clock.GetUtcNow().Returns(Now);
    }

    private EventsApi CreateApi() => new(
        _outboxMessages, _subscriptions, _deliveries, _secrets, _clock);

    private static OutboxMessage BuildMessage(
        string eventType = "SessionRevoked",
        EventPriority priority = EventPriority.HighPriorityRevocation)
    {
        var message = OutboxMessage.Enqueue(
            Guid.CreateVersion7(), eventType, Now, Guid.CreateVersion7(), null,
            "1", null, priority, """{"userId":"01900000-0000-7000-8000-000000000001"}""", Now);
        message.MarkProcessing();
        return message;
    }

    private static WebhookSubscription BuildSubscription(string url = "https://hooks.example.com/cmp")
    {
        var subscription = WebhookSubscription.Create(
            Guid.CreateVersion7(), url, [], "whsec-test", Now);
        return subscription;
    }

    private static WebhookDelivery BuildDelivery(
        Guid eventId, Guid subscriptionId, EventPriority priority = EventPriority.Normal)
    {
        var delivery = WebhookDelivery.Create(eventId, subscriptionId, null, priority, Now);
        delivery.MarkInFlight();
        delivery.MarkTransientFailure(503, null, Now, jitterFactor: 1.0);
        return delivery;
    }

    // ================================================================
    // Suscripciones: creación revela el secreto una sola vez; rotación
    // conserva la clave anterior con ventana de gracia (Doc 10 §5.1 regla 4).
    // ================================================================
    [Fact]
    public async Task CreateSubscriptionRevealsSecretOnceAndStoresIt()
    {
        var api = CreateApi();

        var reveal = await api.CreateSubscriptionAsync(
            new CreateWebhookSubscriptionRequest(
                Guid.CreateVersion7(), "https://hooks.example.com/cmp", ["SessionRevoked"]),
            CancellationToken.None);

        reveal.SigningSecretKeyId.ShouldStartWith("whsec-");
        reveal.SigningSecretPlaintext.Length.ShouldBe(64); // 256 bits hex
        await _secrets.Received(1).StoreAsync(
            reveal.SigningSecretKeyId,
            Arg.Do<byte[]>(bytes => bytes.Length.ShouldBe(32)),
            Arg.Any<CancellationToken>());
        await _subscriptions.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RotateSecretKeepsGraceWindow()
    {
        var subscription = BuildSubscription();
        _subscriptions.FindByIdAsync(subscription.Id, Arg.Any<CancellationToken>())
            .Returns(subscription);
        var api = CreateApi();

        var reveal = await api.RotateSecretAsync(subscription.Id.Value, CancellationToken.None);

        subscription.RotatedSecretKeyId.ShouldBe("whsec-test");
        subscription.RotatedSecretExpiresAt.ShouldNotBeNull();
        subscription.RotatedSecretExpiresAt!.Value.ShouldBe(Now.AddHours(24));
        reveal.SigningSecretKeyId.ShouldNotBe("whsec-test");
    }

    [Fact]
    public async Task RotateUnknownSubscriptionThrows()
    {
        _subscriptions.FindByIdAsync(Arg.Any<WebhookSubscriptionId>(), Arg.Any<CancellationToken>())
            .Returns((WebhookSubscription?)null);

        await Should.ThrowAsync<InvalidOperationException>(() =>
            CreateApi().RotateSecretAsync(Guid.CreateVersion7(), CancellationToken.None));
    }

    [Fact]
    public async Task DeactivateSubscriptionMarksInactive()
    {
        var subscription = BuildSubscription();
        _subscriptions.FindByIdAsync(subscription.Id, Arg.Any<CancellationToken>())
            .Returns(subscription);

        await CreateApi().DeactivateSubscriptionAsync(subscription.Id.Value, CancellationToken.None);

        subscription.IsActive.ShouldBeFalse();
        await _subscriptions.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    // ================================================================
    // Dead Letter: listado con eventType resuelto, reprocesamiento
    // individual (solo DeadLettered) y batch (Doc 10 §5.5, §7.1).
    // ================================================================
    [Fact]
    public async Task GetDeadLettersMapsEventTypeFromOutbox()
    {
        var message = BuildMessage("LicenseSuspended");
        var delivery = BuildDelivery(message.EventId, Guid.CreateVersion7());
        delivery.MarkPermanentFailure(410, null);
        _deliveries.ListDeadLetteredAsync(Arg.Any<CancellationToken>()).Returns([delivery]);
        _outboxMessages.FindByEventIdAsync(message.EventId, Arg.Any<CancellationToken>())
            .Returns(message);

        var result = await CreateApi().GetDeadLettersAsync(CancellationToken.None);

        var dto = result.ShouldHaveSingleItem();
        dto.EventType.ShouldBe("LicenseSuspended");
        dto.LastHttpStatus.ShouldBe(410);
        dto.AttemptCount.ShouldBe(1);
    }

    [Fact]
    public async Task ReprocessDeadLetterOnlyAcceptsDeadLettered()
    {
        var delivery = BuildDelivery(Guid.CreateVersion7(), Guid.CreateVersion7());
        // Estado Pending (no DeadLettered): el reprocesamiento debe rechazar.
        _deliveries.FindByIdAsync(delivery.Id, Arg.Any<CancellationToken>())
            .Returns(delivery);

        var requeued = await CreateApi().ReprocessDeadLetterAsync(delivery.Id.Value, CancellationToken.None);

        requeued.ShouldBeFalse();
    }

    [Fact]
    public async Task ReprocessDeadLetterRequeuesDeadLettered()
    {
        var delivery = BuildDelivery(Guid.CreateVersion7(), Guid.CreateVersion7());
        delivery.MarkPermanentFailure(410, null);
        _deliveries.FindByIdAsync(delivery.Id, Arg.Any<CancellationToken>())
            .Returns(delivery);

        var requeued = await CreateApi().ReprocessDeadLetterAsync(delivery.Id.Value, CancellationToken.None);

        requeued.ShouldBeTrue();
        delivery.Status.ShouldBe(DeliveryStatus.Pending);
        delivery.LastHttpStatus.ShouldBeNull();
    }

    [Fact]
    public async Task ReprocessBatchRequeuesAllDeadLettered()
    {
        var first = BuildDelivery(Guid.CreateVersion7(), Guid.CreateVersion7());
        first.MarkPermanentFailure(410, null);
        var second = BuildDelivery(Guid.CreateVersion7(), Guid.CreateVersion7());
        second.MarkPermanentFailure(410, null);
        _deliveries.ListDeadLetteredAsync(Arg.Any<CancellationToken>()).Returns([first, second]);

        var count = await CreateApi().ReprocessDeadLetterBatchAsync(null, CancellationToken.None);

        count.ShouldBe(2);
        first.Status.ShouldBe(DeliveryStatus.Pending);
        second.Status.ShouldBe(DeliveryStatus.Pending);
    }

    [Fact]
    public async Task ReprocessBatchByEventTypeUsesFilteredQuery()
    {
        _deliveries.ListDeadLetteredByEventTypeAsync("SessionRevoked", Arg.Any<CancellationToken>())
            .Returns([]);

        var count = await CreateApi().ReprocessDeadLetterBatchAsync("SessionRevoked", CancellationToken.None);

        count.ShouldBe(0);
        await _deliveries.DidNotReceive().ListDeadLetteredAsync(Arg.Any<CancellationToken>());
    }

    // ================================================================
    // Sync digest: reconciliación pull M2M (Doc 10 §6.4, §7.3 I20).
    // ================================================================
    [Fact]
    public async Task GetSyncDigestMapsMessagesInRange()
    {
        var message = BuildMessage("SessionRevoked");
        _outboxMessages.ListByRangeAsync(null, Now.AddHours(-1), Now, Arg.Any<CancellationToken>())
            .Returns([message]);

        var digest = await CreateApi().GetSyncDigestAsync(
            null, Now.AddHours(-1), Now, CancellationToken.None);

        digest.Events.ShouldHaveSingleItem();
        digest.Events[0].EventId.ShouldBe(message.EventId);
        digest.Events[0].EventType.ShouldBe("SessionRevoked");
        digest.Events[0].Status.ShouldBe("Processing");
    }

    // ================================================================
    // OutboxDispatcherJob: fan-out por suscripción suscrita; sin
    // suscriptores el mensaje se marca Dispatched (Doc 10 §5.2.1).
    // ================================================================
    [Fact]
    public async Task DispatcherFansOutToSubscribedSubscriptions()
    {
        var message = BuildMessage("SessionRevoked");
        _outboxMessages.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([message]);

        var subscribed = BuildSubscription();
        var unsubscribed = WebhookSubscription.Create(
            Guid.CreateVersion7(), "https://hooks.example.com/other", ["UserRoleChanged"], "whsec-x", Now);
        _subscriptions.ListActiveAsync(Arg.Any<CancellationToken>())
            .Returns([subscribed, unsubscribed]);

        var processed = await new OutboxDispatcherJob(
            _outboxMessages, _subscriptions, _deliveries, _clock)
            .RunAsync(50, CancellationToken.None);

        processed.ShouldBe(1);
        await _deliveries.Received(1).AddAsync(
            Arg.Do<WebhookDelivery>(d => d.SubscriptionId.ShouldBe(subscribed.Id.Value)),
            Arg.Any<CancellationToken>());
        message.Status.ShouldBe(OutboxStatus.Processing); // tiene ramas: no Dispatched aún
    }

    [Fact]
    public async Task DispatcherWithoutSubscribersMarksDispatched()
    {
        var message = BuildMessage("SessionRevoked");
        _outboxMessages.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([message]);
        _subscriptions.ListActiveAsync(Arg.Any<CancellationToken>()).Returns([]);

        await new OutboxDispatcherJob(_outboxMessages, _subscriptions, _deliveries, _clock)
            .RunAsync(50, CancellationToken.None);

        message.Status.ShouldBe(OutboxStatus.Dispatched);
        message.DispatchedAt.ShouldNotBeNull();
        await _deliveries.DidNotReceive().AddAsync(Arg.Any<WebhookDelivery>(), Arg.Any<CancellationToken>());
    }

    // ================================================================
    // WebhookDeliveryJob: clasificación de respuestas y cierre del outbox
    // cuando todas las ramas se resuelven (Doc 10 §5.3-§5.4).
    // ================================================================
    [Fact]
    public async Task DeliveryJobMarksDeliveredOn2xx()
    {
        var message = BuildMessage("SessionRevoked");
        var subscription = BuildSubscription();
        var delivery = WebhookDelivery.Create(message.EventId, subscription.Id.Value, null, EventPriority.Normal, Now);
        _deliveries.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([delivery]);
        _outboxMessages.FindByEventIdAsync(message.EventId, Arg.Any<CancellationToken>()).Returns(message);
        _subscriptions.FindByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        _secrets.ResolveAsync(subscription.SigningSecretKeyId, Arg.Any<CancellationToken>())
            .Returns(new byte[] { 1, 2, 3 });
        _httpSender.SendAsync(Arg.Any<WebhookSendRequest>(), Arg.Any<CancellationToken>())
            .Returns(new WebhookHttpResult(200, null, TimedOut: false));
        _outboxMessages.FindDispatchedCandidatesAsync(Arg.Any<CancellationToken>())
            .Returns([]);

        var processed = await new WebhookDeliveryJob(
            _deliveries, _outboxMessages, _subscriptions, _secrets, _httpSender, _clock)
            .RunAsync(50, CancellationToken.None);

        processed.ShouldBe(1);
        delivery.Status.ShouldBe(DeliveryStatus.Delivered);
        delivery.DeliveredAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task DeliveryJobSchedulesRetryOnTransientError()
    {
        var message = BuildMessage("SessionRevoked");
        var subscription = BuildSubscription();
        var delivery = WebhookDelivery.Create(message.EventId, subscription.Id.Value, null, EventPriority.Normal, Now);
        _deliveries.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([delivery]);
        _outboxMessages.FindByEventIdAsync(message.EventId, Arg.Any<CancellationToken>()).Returns(message);
        _subscriptions.FindByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        _secrets.ResolveAsync(subscription.SigningSecretKeyId, Arg.Any<CancellationToken>())
            .Returns(new byte[] { 1, 2, 3 });
        _httpSender.SendAsync(Arg.Any<WebhookSendRequest>(), Arg.Any<CancellationToken>())
            .Returns(new WebhookHttpResult(503, null, TimedOut: false));
        _outboxMessages.FindDispatchedCandidatesAsync(Arg.Any<CancellationToken>())
            .Returns([]);

        await new WebhookDeliveryJob(
            _deliveries, _outboxMessages, _subscriptions, _secrets, _httpSender, _clock)
            .RunAsync(50, CancellationToken.None);

        delivery.Status.ShouldBe(DeliveryStatus.Pending);
        delivery.LastHttpStatus.ShouldBe(503);
        delivery.NextAttemptAt.ShouldBeGreaterThan(Now);
    }

    [Fact]
    public async Task DeliveryJobDeadLettersOnPermanentError()
    {
        var message = BuildMessage("SessionRevoked");
        var subscription = BuildSubscription();
        var delivery = WebhookDelivery.Create(message.EventId, subscription.Id.Value, null, EventPriority.Normal, Now);
        _deliveries.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([delivery]);
        _outboxMessages.FindByEventIdAsync(message.EventId, Arg.Any<CancellationToken>()).Returns(message);
        _subscriptions.FindByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        _secrets.ResolveAsync(subscription.SigningSecretKeyId, Arg.Any<CancellationToken>())
            .Returns(new byte[] { 1, 2, 3 });
        _httpSender.SendAsync(Arg.Any<WebhookSendRequest>(), Arg.Any<CancellationToken>())
            .Returns(new WebhookHttpResult(410, null, TimedOut: false));
        _outboxMessages.FindDispatchedCandidatesAsync(Arg.Any<CancellationToken>())
            .Returns([]);

        await new WebhookDeliveryJob(
            _deliveries, _outboxMessages, _subscriptions, _secrets, _httpSender, _clock)
            .RunAsync(50, CancellationToken.None);

        delivery.Status.ShouldBe(DeliveryStatus.DeadLettered);
    }

    [Fact]
    public async Task DeliveryJobDeadLettersWhenOutboxMessageMissing()
    {
        var subscription = BuildSubscription();
        var delivery = WebhookDelivery.Create(Guid.CreateVersion7(), subscription.Id.Value, null, EventPriority.Normal, Now);
        _deliveries.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([delivery]);
        _outboxMessages.FindByEventIdAsync(delivery.EventId, Arg.Any<CancellationToken>())
            .Returns((OutboxMessage?)null);
        _outboxMessages.FindDispatchedCandidatesAsync(Arg.Any<CancellationToken>())
            .Returns([]);

        await new WebhookDeliveryJob(
            _deliveries, _outboxMessages, _subscriptions, _secrets, _httpSender, _clock)
            .RunAsync(50, CancellationToken.None);

        delivery.Status.ShouldBe(DeliveryStatus.DeadLettered);
        delivery.LastErrorCode.ShouldBe("OutboxMessageMissing");
    }

    [Fact]
    public async Task DeliveryJobCompletesOutboxWhenAllBranchesSettled()
    {
        var message = BuildMessage("SessionRevoked");
        var subscription = BuildSubscription();
        var delivery = WebhookDelivery.Create(message.EventId, subscription.Id.Value, null, EventPriority.Normal, Now);
        _deliveries.ListDueAsync(Now, 50, Arg.Any<CancellationToken>()).Returns([delivery]);
        _outboxMessages.FindByEventIdAsync(message.EventId, Arg.Any<CancellationToken>()).Returns(message);
        _subscriptions.FindByIdAsync(subscription.Id, Arg.Any<CancellationToken>()).Returns(subscription);
        _secrets.ResolveAsync(subscription.SigningSecretKeyId, Arg.Any<CancellationToken>())
            .Returns(new byte[] { 1, 2, 3 });
        _httpSender.SendAsync(Arg.Any<WebhookSendRequest>(), Arg.Any<CancellationToken>())
            .Returns(new WebhookHttpResult(200, null, TimedOut: false));
        _outboxMessages.FindDispatchedCandidatesAsync(Arg.Any<CancellationToken>())
            .Returns([message]);

        await new WebhookDeliveryJob(
            _deliveries, _outboxMessages, _subscriptions, _secrets, _httpSender, _clock)
            .RunAsync(50, CancellationToken.None);

        message.Status.ShouldBe(OutboxStatus.Dispatched);
        message.DispatchedAt.ShouldNotBeNull();
    }
}
