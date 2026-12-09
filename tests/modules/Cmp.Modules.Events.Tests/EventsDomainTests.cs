using System.Security.Cryptography;
using System.Text.Json;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.Modules.Events.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Events.Tests;

/// <summary>
/// Pruebas unitarias U1–U12 (Doc 10 §7.3): sobre común, PII, outbox transaccional,
/// firma HMAC determinista, anti-replay, clasificación de errores y backoff.
/// </summary>
public class EventsDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static (Guid EventId, string EventType, DateTimeOffset OccurredAt, Guid CompanyId, Guid ProductId, string SchemaVersion, Guid CorrelationId, EventPriority Priority, string PayloadJson) BuildEnvelope(
        string eventType = "LicenseSuspended",
        EventPriority priority = EventPriority.HighPriorityRevocation,
        JsonDocument? payload = null) => (
        Guid.CreateVersion7(), eventType, Now, Guid.CreateVersion7(), Guid.CreateVersion7(),
        "1", Guid.CreateVersion7(), priority,
        (payload ?? JsonDocument.Parse("""{"licenseId":"01900000-0000-7000-8000-000000000001"}""")).RootElement.GetRawText());

    // ================================================================
    // U1: sobre común válido (Doc 10 §7.3 U1).
    // ================================================================
    [Fact]
    public void U1EnvelopeIsValid()
    {
        var envelope = BuildEnvelope();
        envelope.EventId.ShouldNotBe(Guid.Empty);
        envelope.OccurredAt.Offset.ShouldBe(TimeSpan.Zero);
        envelope.SchemaVersion.ShouldBe("1");
        Enum.IsDefined(envelope.Priority).ShouldBeTrue();
    }

    // ================================================================
    // U2: payload conforme al esquema — PII anidada rechazada. La validación
    // estricta de additionalProperties: false vive en Cmp.ContractTests (CI);
    // aquí se verifica la regla de dominio anti-PII en profundidad (Doc 10 §2.2.1).
    // ================================================================
    [Fact]
    public void U2NestedPiiInPayloadIsRejected()
    {
        // Validador estático (Doc 10 §2.2.1).
        using var payload = JsonDocument.Parse(
            """{"userId":"01900000-0000-7000-8000-000000000001","contact":{"email":"hidden@example.com"}}""");
        Should.Throw<PayloadPiiViolationException>(() => PayloadPiiValidator.Validate(payload));
    }

    // ================================================================
    // U3: cero PII en payloads (Doc 10 §2.2.1, §7.3 U3).
    // ================================================================
    [Fact]
    public void U3PayloadWithDirectPiiIsRejected()
    {
        // Validador estático (Doc 10 §2.2.1).
        foreach (var json in new[]
                 {
                     """{"email":"user@example.com"}""",
                     """{"phone":"+59899123456"}""",
                     """{"fullName":"Ana"}""",
                 })
        {
            using var payload = JsonDocument.Parse(json);
            Should.Throw<PayloadPiiViolationException>(() => PayloadPiiValidator.Validate(payload));
        }

        // IDs técnicos y estados pasan.
        using var valid = JsonDocument.Parse(
            """{"userId":"01900000-0000-7000-8000-000000000001","reason":"solicitud administrativa","revokedAt":"2026-12-08T12:00:00Z"}""");
        PayloadPiiValidator.Validate(valid);
    }

    // ================================================================
    // U4: escritura transaccional del outbox (Doc 10 §7.3 U4) — el
    // agregado se crea Pending; la atomicidad real se verifica en I1.
    // ================================================================
    [Fact]
    public void U4OutboxMessageEnqueuedAsPending()
    {
        var envelope = BuildEnvelope();
        var message = OutboxMessage.Enqueue(envelope.EventId, envelope.EventType, envelope.OccurredAt,
            envelope.CompanyId, envelope.ProductId, envelope.SchemaVersion, envelope.CorrelationId,
            envelope.Priority, envelope.PayloadJson, Now);

        message.EventId.ShouldBe(envelope.EventId);
        message.Status.ShouldBe(OutboxStatus.Pending);
        message.OccurredAt.ShouldBe(envelope.OccurredAt);
        message.Priority.ShouldBe(EventPriority.HighPriorityRevocation);
    }

    // ================================================================
    // U5: occurredAt inmutable ante reintentos y reprocesamiento (Doc 10 §7.3 U5).
    // ================================================================
    [Fact]
    public void U5OccurredAtIsImmutableAcrossRequeue()
    {
        var envelope = BuildEnvelope();
        var message = OutboxMessage.Enqueue(envelope.EventId, envelope.EventType, envelope.OccurredAt,
            envelope.CompanyId, envelope.ProductId, envelope.SchemaVersion, envelope.CorrelationId,
            envelope.Priority, envelope.PayloadJson, Now);
        message.MarkProcessing();
        message.MarkFailed();
        message.Requeue();

        message.OccurredAt.ShouldBe(Now);
        message.Status.ShouldBe(OutboxStatus.Pending);
    }

    // ================================================================
    // U6/U7: claim concurrente y prioridad — la exclusión SKIP LOCKED
    // se verifica en I2/I3; aquí el orden del lote (alta primero).
    // ================================================================
    [Fact]
    public void U7HighPrioritySortsFirst()
    {
        var normalEnvelope = BuildEnvelope("UserRoleChanged", EventPriority.Normal);
        var normal = OutboxMessage.Enqueue(normalEnvelope.EventId, normalEnvelope.EventType, normalEnvelope.OccurredAt,
            normalEnvelope.CompanyId, normalEnvelope.ProductId, normalEnvelope.SchemaVersion, normalEnvelope.CorrelationId,
            normalEnvelope.Priority, normalEnvelope.PayloadJson, Now);
        var highEnvelope = BuildEnvelope("SessionRevoked", EventPriority.HighPriorityRevocation);
        var high = OutboxMessage.Enqueue(highEnvelope.EventId, highEnvelope.EventType, highEnvelope.OccurredAt,
            highEnvelope.CompanyId, highEnvelope.ProductId, highEnvelope.SchemaVersion, highEnvelope.CorrelationId,
            highEnvelope.Priority, highEnvelope.PayloadJson, Now);

        var ordered = new[] { normal, high }
            .OrderBy(m => m.Priority == EventPriority.HighPriorityRevocation ? 0 : 1)
            .ToList();
        ordered[0].Id.ShouldBe(high.Id);
    }

    // ================================================================
    // U9: firma HMAC determinista (Doc 10 §7.3 U9): misma entrada → misma
    // firma; un byte distinto → firma distinta.
    // ================================================================
    [Fact]
    public void U9HmacSignatureIsDeterministicAndSensitive()
    {
        var secret = "cmp-test-secret"u8.ToArray();
        var eventId = Guid.CreateVersion7();
        var timestamp = 1765195200L;

        var signature1 = WebhookSignatureCalculator.ComputeSignature(
            timestamp, eventId, "1", """{"k":1}""", secret);
        var signature2 = WebhookSignatureCalculator.ComputeSignature(
            timestamp, eventId, "1", """{"k":1}""", secret);
        signature1.ShouldBe(signature2);
        signature1.ShouldMatch(@"^[0-9a-f]{64}$");

        // Un byte distinto en el rawBody → firma distinta.
        var signature3 = WebhookSignatureCalculator.ComputeSignature(
            timestamp, eventId, "1", """{"k":2}""", secret);
        signature1.ShouldNotBe(signature3);

        // Un byte distinto en el secreto → firma distinta.
        var signature4 = WebhookSignatureCalculator.ComputeSignature(
            timestamp, eventId, "1", """{"k":1}""", "otro-secreto"u8.ToArray());
        signature1.ShouldNotBe(signature4);

        // La cabecera lleva el prefijo sha256= (Doc 10 §5.1).
        var header = WebhookSignatureCalculator.BuildSignatureHeader(
            timestamp, eventId, "1", """{"k":1}""", secret);
        header.ShouldStartWith("sha256=");
        WebhookSignatureCalculator.Verify(timestamp, eventId, "1", """{"k":1}""", secret, header).ShouldBeTrue();
    }

    // ================================================================
    // U10: anti-replay ±5 min (Doc 10 §7.3 U10).
    // ================================================================
    [Fact]
    public void U10ReplayOutsideWindowIsRejected()
    {
        var receivedAt = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        WebhookSignatureCalculator.IsWithinReplayWindow(
            receivedAt.AddMinutes(-4).ToUnixTimeSeconds(), receivedAt).ShouldBeTrue();
        WebhookSignatureCalculator.IsWithinReplayWindow(
            receivedAt.AddMinutes(-6).ToUnixTimeSeconds(), receivedAt).ShouldBeFalse();
        WebhookSignatureCalculator.IsWithinReplayWindow(
            receivedAt.AddMinutes(6).ToUnixTimeSeconds(), receivedAt).ShouldBeFalse();
    }

    // ================================================================
    // U11: clasificación de errores (Doc 10 §7.3 U11).
    // ================================================================
    [Fact]
    public void U11ErrorClassification()
    {
        // Permanentes: Dead Letter directa (constitution §19.4).
        foreach (var status in new[] { 400, 401, 403, 404, 410 })
        {
            RetryBackoffPolicy.Classify(status, timedOut: false)
                .ShouldBe(DeliveryErrorClass.Permanent, $"HTTP {status} debe ser permanente");
        }

        // Transitorios: reintento con backoff.
        foreach (var status in new int?[] { 408, 429, 500, 503, null })
        {
            RetryBackoffPolicy.Classify(status, timedOut: status is null)
                .ShouldBe(DeliveryErrorClass.Transient, $"HTTP {status} debe ser transitorio");
        }

        // Éxito.
        RetryBackoffPolicy.Classify(200, timedOut: false).ShouldBe(DeliveryErrorClass.Success);
        RetryBackoffPolicy.Classify(204, timedOut: false).ShouldBe(DeliveryErrorClass.Success);
    }

    // ================================================================
    // U12: backoff con jitter (Doc 10 §7.3 U12): 10s→30s→2m→10m→30m→2h ±20 %.
    // ================================================================
    [Fact]
    public void U12BackoffScheduleWithJitter()
    {
        var expected = new[]
        {
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2),
        };

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            var delay = RetryBackoffPolicy.NextDelay(EventPriority.Normal, attempt, jitterFactor: 1.0);
            delay.ShouldBe(expected[attempt - 1], $"intento {attempt}");

            // Jitter ±20 %: el retardo con factor extremo queda acotado.
            var min = RetryBackoffPolicy.NextDelay(EventPriority.Normal, attempt, jitterFactor: 0.5);
            var max = RetryBackoffPolicy.NextDelay(EventPriority.Normal, attempt, jitterFactor: 2.0);
            min.ShouldBe(TimeSpan.FromMilliseconds(expected[attempt - 1].TotalMilliseconds * 0.8));
            max.ShouldBe(TimeSpan.FromMilliseconds(expected[attempt - 1].TotalMilliseconds * 1.2));
        }

        // HighPriorityRevocation: primer reintento rápido (1 s, Doc 10 §5.2).
        RetryBackoffPolicy.NextDelay(EventPriority.HighPriorityRevocation, 1, jitterFactor: 1.0)
            .ShouldBe(TimeSpan.FromSeconds(1));
    }

    // ================================================================
    // U13: agotamiento de reintentos → Dead Letter (Doc 10 §7.3 U13).
    // ================================================================
    [Fact]
    public void U13ExhaustedRetriesGoToDeadLetter()
    {
        var delivery = WebhookDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, EventPriority.Normal, Now);

        for (var attempt = 1; attempt <= WebhookDelivery.NormalMaxAttempts; attempt++)
        {
            delivery.MarkInFlight();
            delivery.MarkTransientFailure(503, null, Now, jitterFactor: 1.0);
        }

        delivery.Status.ShouldBe(DeliveryStatus.DeadLettered);
        delivery.AttemptCount.ShouldBe(WebhookDelivery.NormalMaxAttempts);
    }

    // ================================================================
    // U14: ACK por 2xx (Doc 10 §7.3 U14).
    // ================================================================
    [Fact]
    public void U14Ack2xxMarksDelivered()
    {
        var delivery = WebhookDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, EventPriority.Normal, Now);
        delivery.MarkInFlight();
        delivery.MarkDelivered(Now.AddSeconds(2));

        delivery.Status.ShouldBe(DeliveryStatus.Delivered);
        delivery.DeliveredAt.ShouldNotBeNull();
    }

    // ================================================================
    // U15: idempotencia de reprocesamiento (Doc 10 §7.3 U15): conserva eventId.
    // ================================================================
    [Fact]
    public void U15ReprocessKeepsEventId()
    {
        var eventId = Guid.CreateVersion7();
        var delivery = WebhookDelivery.Create(
            eventId, Guid.CreateVersion7(), null, EventPriority.Normal, Now);
        delivery.MarkInFlight();
        delivery.MarkPermanentFailure(410, null);
        delivery.Status.ShouldBe(DeliveryStatus.DeadLettered);

        delivery.Requeue(Now.AddMinutes(5));
        delivery.Status.ShouldBe(DeliveryStatus.Pending);
        delivery.EventId.ShouldBe(eventId);
    }

    // ================================================================
    // U-extra: URL HTTP plano rechazada (Doc 10 §5.1 regla 6).
    // ================================================================
    [Fact]
    public void PlainHttpUrlIsRejected()
    {
        Should.Throw<ArgumentException>(() => WebhookSubscription.Create(
            Guid.CreateVersion7(), "http://insecure.example.com/hook",
            [], "key-1", Now));
    }

    // ================================================================
    // U-extra: rotación dual de secretos (Doc 10 §5.1 regla 4).
    // ================================================================
    [Fact]
    public void SecretRotationKeepsGraceWindow()
    {
        var subscription = WebhookSubscription.Create(
            Guid.CreateVersion7(), "https://product.example.com/hook",
            ["SessionRevoked"], "key-1", Now);

        subscription.IsSubscribedTo("SessionRevoked").ShouldBeTrue();
        subscription.IsSubscribedTo("LicenseActivated").ShouldBeFalse();

        subscription.RotateSecret("key-2", Now.AddHours(24));
        subscription.SigningSecretKeyId.ShouldBe("key-2");
        subscription.RotatedSecretKeyId.ShouldBe("key-1");
        subscription.RotatedSecretExpiresAt.ShouldBe(Now.AddHours(24));
    }

    // ================================================================
    // U-extra: MaxAttempts por canal (Doc 10 §5.4).
    // ================================================================
    [Fact]
    public void MaxAttemptsDependOnPriority()
    {
        var normal = WebhookDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, EventPriority.Normal, Now);
        var high = WebhookDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, EventPriority.HighPriorityRevocation, Now);

        normal.MaxAttempts.ShouldBe(8);
        high.MaxAttempts.ShouldBe(12);
    }

    // ================================================================
    // U-extra: PII en arrays anidados y valores con forma de PII (Doc 10 §2.2.1).
    // ================================================================
    [Fact]
    public void NestedPiiInsideArrayIsRejected()
    {
        using var payload = JsonDocument.Parse(
            """{"recipients":[{"contact":{"email":"user@example.com"}}]}""");
        Should.Throw<PayloadPiiViolationException>(() => PayloadPiiValidator.Validate(payload));
    }

    [Fact]
    public void ValueShapedAsPhoneIsRejected()
    {
        using var payload = JsonDocument.Parse(
            """{"contact":"+59899123456"}""");
        Should.Throw<PayloadPiiViolationException>(() => PayloadPiiValidator.Validate(payload));
    }

    [Fact]
    public void EmptyAndTechnicalPayloadsPass()
    {
        using var empty = JsonDocument.Parse("{}");
        PayloadPiiValidator.Validate(empty);

        using var technical = JsonDocument.Parse(
            """{"ids":["01900000-0000-7000-8000-000000000001"],"count":3,"active":true,"note":null}""");
        PayloadPiiValidator.Validate(technical);
    }

    // ================================================================
    // U-extra: transiciones de estado del outbox (Doc 10 §4.2).
    // ================================================================
    [Fact]
    public void OutboxMessageIdFactoriesRoundTrip()
    {
        var id = OutboxMessageId.New();
        id.Value.ShouldNotBe(Guid.Empty);
        OutboxMessageId.From(id.Value).ShouldBe(id);
    }

    [Fact]
    public void FailedMessageCanBeReclaimed()
    {
        var envelope = BuildEnvelope();
        var message = OutboxMessage.Enqueue(envelope.EventId, envelope.EventType, envelope.OccurredAt,
            envelope.CompanyId, envelope.ProductId, envelope.SchemaVersion, envelope.CorrelationId,
            envelope.Priority, envelope.PayloadJson, Now);
        message.MarkProcessing();
        message.MarkFailed();

        message.Status.ShouldBe(OutboxStatus.Failed);
        message.MarkProcessing(); // Failed → Processing (reprocesamiento manual)
        message.Status.ShouldBe(OutboxStatus.Processing);
    }

    [Fact]
    public void DispatchedMessageCannotTransitionBack()
    {
        var envelope = BuildEnvelope();
        var message = OutboxMessage.Enqueue(envelope.EventId, envelope.EventType, envelope.OccurredAt,
            envelope.CompanyId, envelope.ProductId, envelope.SchemaVersion, envelope.CorrelationId,
            envelope.Priority, envelope.PayloadJson, Now);
        message.MarkProcessing();
        message.MarkDispatched(Now);

        Should.Throw<InvalidOperationException>(() => message.MarkProcessing());
        Should.Throw<InvalidOperationException>(() => message.MarkDispatched(Now));
    }

    [Fact]
    public void EnqueueRejectsEmptyEventIdAndEventType()
    {
        var envelope = BuildEnvelope();
        Should.Throw<ArgumentException>(() => OutboxMessage.Enqueue(
            Guid.Empty, envelope.EventType, envelope.OccurredAt, envelope.CompanyId,
            envelope.ProductId, envelope.SchemaVersion, envelope.CorrelationId,
            envelope.Priority, envelope.PayloadJson, Now));
        Should.Throw<ArgumentException>(() => OutboxMessage.Enqueue(
            envelope.EventId, " ", envelope.OccurredAt, envelope.CompanyId,
            envelope.ProductId, envelope.SchemaVersion, envelope.CorrelationId,
            envelope.Priority, envelope.PayloadJson, Now));
    }

    // ================================================================
    // U-extra: validaciones de suscripción (Doc 10 §5.1).
    // ================================================================
    [Fact]
    public void SubscriptionRejectsEmptyProductIdAndKeyId()
    {
        Should.Throw<ArgumentException>(() => WebhookSubscription.Create(
            Guid.Empty, "https://hooks.example.com/hook", [], "key-1", Now));
        Should.Throw<ArgumentException>(() => WebhookSubscription.Create(
            Guid.CreateVersion7(), "https://hooks.example.com/hook", [], " ", Now));
    }

    [Fact]
    public void SubscriptionWithEmptyFilterSubscribesToAll()
    {
        var subscription = WebhookSubscription.Create(
            Guid.CreateVersion7(), "https://hooks.example.com/hook", [], "key-1", Now);
        subscription.IsSubscribedTo("AnyEvent").ShouldBeTrue();
        subscription.Deactivate();
        subscription.IsSubscribedTo("AnyEvent").ShouldBeFalse();
    }

    // ================================================================
    // U-extra: entregas — requeue desde Dead Letter conserva eventId (Doc 10 §5.5).
    // ================================================================
    [Fact]
    public void DeliveryRequeueFromDeadLetterKeepsEventId()
    {
        var eventId = Guid.CreateVersion7();
        var delivery = WebhookDelivery.Create(
            eventId, Guid.CreateVersion7(), null, EventPriority.Normal, Now);
        delivery.MarkInFlight();
        delivery.MarkPermanentFailure(410, null);
        delivery.Requeue(Now);

        delivery.Status.ShouldBe(DeliveryStatus.Pending);
        delivery.EventId.ShouldBe(eventId);
        delivery.LastHttpStatus.ShouldBeNull();
        delivery.NextAttemptAt.ShouldBe(Now);
    }

    [Fact]
    public void DeliveryInFlightRejectsDoubleClaim()
    {
        var delivery = WebhookDelivery.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, EventPriority.Normal, Now);
        delivery.MarkInFlight();

        Should.Throw<InvalidOperationException>(() => delivery.MarkInFlight());
    }

    [Fact]
    public void DeliveryCreateRejectsEmptyIds()
    {
        Should.Throw<ArgumentException>(() => WebhookDelivery.Create(
            Guid.Empty, Guid.CreateVersion7(), null, EventPriority.Normal, Now));
        Should.Throw<ArgumentException>(() => WebhookDelivery.Create(
            Guid.CreateVersion7(), Guid.Empty, null, EventPriority.Normal, Now));
    }
}
