using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.PublicApi;
using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Cmp.Modules.Privacy.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Privacy.Tests;

/// <summary>Pruebas del agregado LegalHold (Doc 13 §4.2).</summary>
public sealed class LegalHoldTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PlaceCreatesActiveHoldWithoutPii()
    {
        var hold = LegalHold.Place(UserId, null, LegalHoldType.LitigationAuthority,
            "Litigio en curso; conservación hasta sentencia.", Now);

        hold.Status.ShouldBe(LegalHoldStatus.Active);
        hold.Reason.ShouldBe("Litigio en curso; conservación hasta sentencia.");
        hold.ExpiresAtUtc.ShouldBeNull();
        hold.IsActiveAsOf(Now).ShouldBeTrue();
    }

    [Fact]
    public void PlaceWithExpiryRequiresFutureDate()
    {
        Should.Throw<ArgumentException>(() => LegalHold.Place(
            UserId, null, LegalHoldType.BillingRetention, "Obligación fiscal", Now, Now.AddDays(-1)));
    }

    [Fact]
    public void PlaceWithoutReasonIsRejected()
    {
        Should.Throw<ArgumentException>(() => LegalHold.Place(
            UserId, null, LegalHoldType.BillingRetention, "  ", Now));
    }

    [Fact]
    public void ExpiredHoldIsNotActive()
    {
        var hold = LegalHold.Place(UserId, null, LegalHoldType.BillingRetention,
            "Obligación fiscal vigente", Now.AddDays(-10), Now.AddDays(-1));
        hold.IsActiveAsOf(Now).ShouldBeFalse();
    }

    [Fact]
    public void ReleaseMarksReleasedAndPreservesEvidence()
    {
        var hold = LegalHold.Place(UserId, null, LegalHoldType.BillingRetention,
            "Obligación fiscal", Now);
        var actor = Guid.CreateVersion7();

        hold.Release(actor, Now.AddDays(5));

        hold.Status.ShouldBe(LegalHoldStatus.Released);
        hold.ReleasedAtUtc.ShouldNotBeNull();
        hold.ReleasedByUserId.ShouldBe(actor);
        hold.Reason.ShouldNotBeNullOrWhiteSpace(); // la evidencia de la retención se conserva
        hold.IsActiveAsOf(Now.AddDays(6)).ShouldBeFalse();
    }

    [Fact]
    public void DoubleReleaseIsRejected()
    {
        var hold = LegalHold.Place(UserId, null, LegalHoldType.LitigationAuthority, "Litigio", Now);
        hold.Release(Guid.CreateVersion7(), Now);

        Should.Throw<InvalidOperationException>(() => hold.Release(Guid.CreateVersion7(), Now));
    }
}

/// <summary>Pruebas del servicio de bloqueos legales (Doc 13 §4.2).</summary>
public sealed class LegalHoldServiceTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    private readonly ILegalHoldRepository _holds = Substitute.For<ILegalHoldRepository>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    private LegalHoldService CreateService() => new(
        _holds,
        _audit,
        new FixedClock(Now),
        NullLogger<LegalHoldService>.Instance);

    [Fact]
    public async Task PlacePersistsHoldAndAudits()
    {
        var service = CreateService();
        var result = await service.PlaceAsync(
            new PlaceLegalHoldCommand(UserId, null, LegalHoldType.BillingRetention,
                "Obligación fiscal vigente hasta el cierre del ejercicio.", Now.AddDays(90)),
            ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(LegalHoldStatus.Active);
        result.Value.ExpiresAtUtc.ShouldBe(Now.AddDays(90));
        await _holds.Received(1).AddAsync(Arg.Any<LegalHold>(), Arg.Any<CancellationToken>());
        await _audit.Received(1).RecordAsync(Arg.Any<AuditEntryDraft>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlaceWithPiiReasonIsRejected()
    {
        var service = CreateService();
        var result = await service.PlaceAsync(
            new PlaceLegalHoldCommand(UserId, null, LegalHoldType.LitigationAuthority,
                "Requerimiento para juan.perez@example.com", null),
            ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Notes.PiiDetected");
        await _holds.DidNotReceive().AddAsync(Arg.Any<LegalHold>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReleaseMarksHoldReleased()
    {
        var hold = LegalHold.Place(UserId, null, LegalHoldType.LitigationAuthority, "Litigio", Now);
        _holds.GetByIdAsync(Arg.Any<LegalHoldId>(), Arg.Any<CancellationToken>()).Returns(hold);

        var service = CreateService();
        var result = await service.ReleaseAsync(hold.Id.Value, ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(LegalHoldStatus.Released);
        result.Value.ReleasedByUserId.ShouldBe(ActorId);
        await _holds.Received(1).UpdateAsync(hold, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReleaseUnknownHoldReturnsNotFound()
    {
        _holds.GetByIdAsync(Arg.Any<LegalHoldId>(), Arg.Any<CancellationToken>())
            .Returns((LegalHold?)null);

        var service = CreateService();
        var result = await service.ReleaseAsync(Guid.CreateVersion7(), ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.LegalHold.NotFound");
    }

    [Fact]
    public async Task ReleaseAlreadyReleasedReturnsConflict()
    {
        var hold = LegalHold.Place(UserId, null, LegalHoldType.LitigationAuthority, "Litigio", Now);
        hold.Release(Guid.CreateVersion7(), Now);
        _holds.GetByIdAsync(Arg.Any<LegalHoldId>(), Arg.Any<CancellationToken>()).Returns(hold);

        var service = CreateService();
        var result = await service.ReleaseAsync(hold.Id.Value, ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.LegalHold.AlreadyReleased");
    }

    /// <summary>TimeProvider fijo para pruebas deterministas (constitution §23.5).</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

/// <summary>Pruebas del verificador compuesto de bloqueos legales (Doc 13 §4.2).</summary>
public sealed class CompositeLegalHoldProviderTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RegisteredHoldBlocksShredding()
    {
        var holds = Substitute.For<ILegalHoldRepository>();
        var identity = Substitute.For<IIdentityPrivacyApi>();
        holds.ListActiveByUserAsync(UserId, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([LegalHold.Place(UserId, null, LegalHoldType.SecurityIncidentEvidence,
                "Evidencias de incidente en curso", Now)]);

        var provider = new CompositeLegalHoldProvider(holds, identity, new FixedClock(Now));
        var reason = await provider.GetActiveLegalHoldReasonAsync(UserId);

        reason.ShouldNotBeNull();
        reason.ShouldContain("SecurityIncidentEvidence");
    }

    [Fact]
    public async Task SoleRepresentativeBlocksShredding()
    {
        var holds = Substitute.For<ILegalHoldRepository>();
        var identity = Substitute.For<IIdentityPrivacyApi>();
        holds.ListActiveByUserAsync(UserId, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);
        identity.IsSoleActiveRepresentativeAsync(UserId, Arg.Any<CancellationToken>()).Returns(true);

        var provider = new CompositeLegalHoldProvider(holds, identity, new FixedClock(Now));
        var reason = await provider.GetActiveLegalHoldReasonAsync(UserId);

        reason.ShouldNotBeNull();
        reason.ShouldContain("único representante");
    }

    [Fact]
    public async Task NoHoldsReturnsNull()
    {
        var holds = Substitute.For<ILegalHoldRepository>();
        var identity = Substitute.For<IIdentityPrivacyApi>();
        holds.ListActiveByUserAsync(UserId, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([]);
        identity.IsSoleActiveRepresentativeAsync(UserId, Arg.Any<CancellationToken>()).Returns(false);

        var provider = new CompositeLegalHoldProvider(holds, identity, new FixedClock(Now));
        (await provider.GetActiveLegalHoldReasonAsync(UserId)).ShouldBeNull();
    }

    /// <summary>TimeProvider fijo para pruebas deterministas (constitution §23.5).</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
