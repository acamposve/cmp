using Cmp.BuildingBlocks.Domain;
using Shouldly;
using Xunit;

namespace Cmp.BuildingBlocks.Tests.Domain;

public class UuidV7GeneratorTests
{
    [Fact]
    public void GeneratedGuidIsVersion7()
    {
        var guid = UuidV7Generator.Instance.NewGuid();

        // La versión ocupa los 4 bits altos del tercer grupo (13.º dígito hex).
        var version = Convert.ToInt32(guid.ToString("N")[12].ToString(), 16);
        version.ShouldBe(7);
    }

    [Fact]
    public void GeneratedGuidHasRfcVariant()
    {
        var guid = UuidV7Generator.Instance.NewGuid();

        // El variante RFC 4122 ocupa los 2 bits altos del 17.º dígito (8, 9, a o b).
        var variantChar = guid.ToString("N")[16];
        "89ab".ShouldContain(variantChar);
    }

    [Fact]
    public void GeneratedGuidsAreUnique()
    {
        var generator = new UuidV7Generator();
        var seen = new HashSet<Guid>();

        for (var i = 0; i < 10_000; i++)
        {
            seen.Add(generator.NewGuid()).ShouldBeTrue();
        }

        seen.Count.ShouldBe(10_000);
    }

    [Fact]
    public void GeneratedGuidsSortChronologically()
    {
        var generator = new UuidV7Generator();
        var guids = new List<Guid>();

        for (var i = 0; i < 500; i++)
        {
            guids.Add(generator.NewGuid());
            Thread.Sleep(1); // garantizar avance del timestamp de 48 bits
        }

        var sorted = guids.OrderBy(g => g).ToList();

        // UUID v7 ordena lexicográficamente igual que cronológicamente.
        sorted.ShouldBe(guids);
    }

    [Fact]
    public void GuidsGeneratedLaterHaveGreaterTimestampPrefix()
    {
        var generator = new UuidV7Generator();
        var earlier = generator.NewGuid();

        Thread.Sleep(5);

        var later = generator.NewGuid();

        earlier.ToString("N")[..13].ShouldBeLessThan(later.ToString("N")[..13]);
    }

    [Fact]
    public void StaticInstanceIsAvailable()
    {
        UuidV7Generator.Instance.ShouldNotBeNull();
        UuidV7Generator.Instance.NewGuid().ShouldNotBe(Guid.Empty);
    }
}

public class SystemClockTests
{
    [Fact]
    public void UtcNowReturnsUtcOffset()
    {
        var clock = new SystemClock();

        clock.UtcNow.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void UtcNowIsCloseToRealTime()
    {
        var clock = new SystemClock();
        var before = DateTimeOffset.UtcNow;

        var now = clock.UtcNow;

        (now - before).ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(5));
        (now - before).ShouldBeGreaterThanOrEqualTo(TimeSpan.Zero);
    }

    [Fact]
    public void CustomTimeProviderIsRespected()
    {
        var fakeTime = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var provider = new FakeTimeProvider(fakeTime);
        var clock = new SystemClock(provider);

        clock.UtcNow.ShouldBe(fakeTime);
    }

    [Fact]
    public void StaticInstanceIsAvailable()
    {
        SystemClock.Instance.ShouldNotBeNull();
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
