using Cmp.BuildingBlocks.Domain;
using Shouldly;
using Xunit;

namespace Cmp.BuildingBlocks.Tests.Domain;

// ---- Fakes de prueba ----

internal sealed record TestDomainEvent(Guid EventId, DateTimeOffset OccurredAtUtc) : IDomainEvent;

internal sealed class TestEntity : Entity<Guid>
{
    public TestEntity(Guid id) : base(id)
    {
    }
}

internal sealed class TestAggregate : AggregateRoot<Guid>
{
    public TestAggregate(Guid id) : base(id)
    {
    }

    public void Raise(Guid eventId) => AddDomainEvent(new TestDomainEvent(eventId, DateTimeOffset.UtcNow));
}

internal sealed class AddressVo : ValueObject
{
    public AddressVo(string street, string city, int number)
    {
        Street = street;
        City = city;
        Number = number;
    }

    public string Street { get; }
    public string City { get; }
    public int Number { get; }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Street;
        yield return City;
        yield return Number;
    }
}

internal sealed class MoneyVo : ValueObject
{
    public MoneyVo(string currency, long minorUnits)
    {
        Currency = currency;
        MinorUnits = minorUnits;
    }

    public string Currency { get; }
    public long MinorUnits { get; }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Currency;
        yield return MinorUnits;
    }
}

// ---- Tests ----

public class EntityTests
{
    private static readonly Guid IdA = Guid.CreateVersion7();

    [Fact]
    public void EntitiesWithSameIdAndTypeAreEqual()
    {
        var a = new TestEntity(IdA);
        var b = new TestEntity(IdA);

        (a == b).ShouldBeTrue();
        a.Equals(b).ShouldBeTrue();
        a.GetHashCode().ShouldBe(b.GetHashCode());
    }

    [Fact]
    public void EntitiesWithDifferentIdsAreNotEqual()
    {
        var a = new TestEntity(IdA);
        var b = new TestEntity(Guid.CreateVersion7());

        (a != b).ShouldBeTrue();
        a.Equals(b).ShouldBeFalse();
    }

    [Fact]
    public void EntitiesOfDifferentTypesAreNeverEqual()
    {
        var entity = new TestEntity(IdA);
        var aggregate = new TestAggregate(IdA);

        entity.Equals(aggregate).ShouldBeFalse();
    }

    [Fact]
    public void EntityComparedToNullIsNotEqual()
    {
        var entity = new TestEntity(IdA);

        (entity == null).ShouldBeFalse();
        (entity != null).ShouldBeTrue();
    }

    [Fact]
    public void NullEntityEqualsNull()
    {
        TestEntity? nullEntity = null;

        (nullEntity == (TestEntity?)null).ShouldBeTrue();
    }

    [Fact]
    public void TransientEntitiesCompareByReference()
    {
        var a = new TestEntity(default);
        var b = new TestEntity(default);

        a.Equals(b).ShouldBeFalse();
        a.Equals((object?)a).ShouldBeTrue();
    }
}

public class AggregateRootTests
{
    [Fact]
    public void NewAggregateHasNoDomainEvents()
    {
        var aggregate = new TestAggregate(Guid.CreateVersion7());

        aggregate.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void AddDomainEventRegistersEvent()
    {
        var aggregate = new TestAggregate(Guid.CreateVersion7());
        var eventId = Guid.CreateVersion7();

        aggregate.Raise(eventId);

        aggregate.DomainEvents.ShouldHaveSingleItem();
        aggregate.DomainEvents.Single().EventId.ShouldBe(eventId);
    }

    [Fact]
    public void AddDomainEventAccumulatesMultipleEvents()
    {
        var aggregate = new TestAggregate(Guid.CreateVersion7());

        aggregate.Raise(Guid.CreateVersion7());
        aggregate.Raise(Guid.CreateVersion7());
        aggregate.Raise(Guid.CreateVersion7());

        aggregate.DomainEvents.Count.ShouldBe(3);
    }

    [Fact]
    public void ClearDomainEventsEmptiesCollection()
    {
        var aggregate = new TestAggregate(Guid.CreateVersion7());

        aggregate.Raise(Guid.CreateVersion7());
        aggregate.Raise(Guid.CreateVersion7());

        aggregate.ClearDomainEvents();

        aggregate.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void DomainEventCarriesUtcTimestamp()
    {
        var aggregate = new TestAggregate(Guid.CreateVersion7());
        var before = DateTimeOffset.UtcNow;

        aggregate.Raise(Guid.CreateVersion7());

        var occurredAt = aggregate.DomainEvents.Single().OccurredAtUtc;
        occurredAt.Offset.ShouldBe(TimeSpan.Zero);
        occurredAt.ShouldBeGreaterThanOrEqualTo(before);
    }
}

public class ValueObjectTests
{
    [Fact]
    public void SameComponentsAreEqual()
    {
        var a = new AddressVo("Av. Italia", "Montevideo", 1234);
        var b = new AddressVo("Av. Italia", "Montevideo", 1234);

        a.Equals(b).ShouldBeTrue();
        (a == b).ShouldBeTrue();
        a.GetHashCode().ShouldBe(b.GetHashCode());
    }

    [Fact]
    public void DifferentComponentBreaksEquality()
    {
        var a = new AddressVo("Av. Italia", "Montevideo", 1234);
        var b = new AddressVo("Av. Italia", "Montevideo", 5678);

        a.Equals(b).ShouldBeFalse();
        (a != b).ShouldBeTrue();
    }

    [Fact]
    public void DifferentTypesAreNeverEqualEvenWithSameComponents()
    {
        var address = new AddressVo("x", "y", 1);
        var money = new MoneyVo("x", 1);

        address.Equals(money).ShouldBeFalse();
    }

    [Fact]
    public void NullComparisonWorks()
    {
        var address = new AddressVo("a", "b", 1);

        (address == null).ShouldBeFalse();
        (null == address).ShouldBeFalse();
        ((AddressVo?)null == (AddressVo?)null).ShouldBeTrue();
    }

    [Fact]
    public void NullComponentParticipatesInEquality()
    {
        var a = new AddressVo(null!, "Montevideo", 1);
        var b = new AddressVo(null!, "Montevideo", 1);

        a.Equals(b).ShouldBeTrue();
    }
}
