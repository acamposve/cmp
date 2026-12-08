using System.Text.Json;
using Cmp.BuildingBlocks.Contracts;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Shouldly;
using Xunit;

namespace Cmp.BuildingBlocks.Tests.EventContracts;

public class IntegrationEventEnvelopeTests
{
    private static IntegrationEventEnvelope CreateEnvelope(
        EventPriority priority = EventPriority.Normal,
        bool globalCatalogEvent = false,
        string? eventType = null) => new(
        EventId: Guid.CreateVersion7(),
        EventType: eventType ?? "LicenseSuspended",
        OccurredAtUtc: DateTimeOffset.UtcNow,
        CompanyId: globalCatalogEvent ? null : Guid.CreateVersion7(),
        ProductId: globalCatalogEvent ? null : Guid.CreateVersion7(),
        SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
        CorrelationId: Guid.CreateVersion7(),
        Priority: priority,
        Payload: JsonDocument.Parse("""{"licenseId":"01950000-0000-7000-8000-000000000000"}"""));

    [Fact]
    public void EnvelopeCarriesAllDoc10Fields()
    {
        var envelope = CreateEnvelope();

        envelope.EventId.ShouldNotBe(Guid.Empty);
        envelope.EventType.ShouldBe("LicenseSuspended");
        envelope.SchemaVersion.ShouldBe("1");
        envelope.Priority.ShouldBe(EventPriority.Normal);
        envelope.Payload.ShouldNotBeNull();
    }

    [Fact]
    public void EventIdIsUuidV7()
    {
        var envelope = CreateEnvelope();

        var version = Convert.ToInt32(envelope.EventId.ToString("N")[12].ToString(), 16);
        version.ShouldBe(7);
    }

    [Fact]
    public void OccurredAtIsUtc()
    {
        var envelope = CreateEnvelope();

        envelope.OccurredAtUtc.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void CompanyIdAndProductIdAreNullable()
    {
        var envelope = CreateEnvelope(globalCatalogEvent: true);

        envelope.CompanyId.ShouldBeNull();
        envelope.ProductId.ShouldBeNull();
    }

    [Fact]
    public void PrioritySupportsHighPriorityRevocation()
    {
        var envelope = CreateEnvelope(priority: EventPriority.HighPriorityRevocation);

        envelope.Priority.ShouldBe(EventPriority.HighPriorityRevocation);
    }

    [Fact]
    public void CurrentSchemaVersionIsOne()
    {
        IntegrationEventEnvelope.CurrentSchemaVersion.ShouldBe("1");
    }

    [Fact]
    public void EnvelopeEqualityIsStructural()
    {
        var payload = JsonDocument.Parse("""{"k":1}""");
        var eventId = Guid.CreateVersion7();
        var occurredAt = DateTimeOffset.UtcNow;

        var a = new IntegrationEventEnvelope(eventId, "SessionRevoked", occurredAt, null, null, "1", null, EventPriority.HighPriorityRevocation, payload);
        var b = new IntegrationEventEnvelope(eventId, "SessionRevoked", occurredAt, null, null, "1", null, EventPriority.HighPriorityRevocation, payload);

        a.ShouldBe(b);
    }

    [Fact]
    public void EnvelopeRoundTripsThroughJson()
    {
        var envelope = CreateEnvelope();

        var json = JsonSerializer.Serialize(envelope);
        var restored = JsonSerializer.Deserialize<IntegrationEventEnvelope>(json);

        restored.ShouldNotBeNull();
        restored!.EventId.ShouldBe(envelope.EventId);
        restored.EventType.ShouldBe(envelope.EventType);
        restored.Priority.ShouldBe(envelope.Priority);
        restored.SchemaVersion.ShouldBe("1");
    }

    [Fact]
    public void IntegrationEventBaseHasDefaults()
    {
        var evt = new StubIntegrationEvent();

        evt.EventId.ShouldBe(Guid.Empty);
        evt.OccurredAtUtc.ShouldBe(default);
    }

    private sealed record StubIntegrationEvent : IntegrationEvent;
}
