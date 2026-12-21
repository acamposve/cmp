using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Privacy.Tests;

/// <summary>
/// Pruebas del CryptoShreddingVerificationJob (Doc 13 §4.3 regla 4): la
/// re-verificación periódica de irrecuperabilidad es fail-closed ante deriva.
/// </summary>
public sealed class CryptoShreddingVerificationJobTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();

    private readonly IShreddingExecutionRepository _executions = Substitute.For<IShreddingExecutionRepository>();
    private readonly ICryptoShreddingOrchestrator _shredding = Substitute.For<ICryptoShreddingOrchestrator>();

    private CryptoShreddingVerificationJob CreateJob() => new(
        _executions,
        _shredding,
        NullLogger<CryptoShreddingVerificationJob>.Instance);

    [Fact]
    public async Task VerifiedExecutionsAreCounted()
    {
        var execution = ShreddingExecution.Record(
            UserId, null, ActorId, ShreddingVerification.Verified, 2, DateTimeOffset.UtcNow);
        _executions.ListRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([execution]);
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>()).Returns(true);

        var job = CreateJob();
        var verified = await job.VerifyRecentExecutionsAsync();

        verified.ShouldBe(1);
    }

    [Fact]
    public async Task DriftIsDetectedAndNotCountedAsVerified()
    {
        var execution = ShreddingExecution.Record(
            UserId, null, ActorId, ShreddingVerification.Verified, 2, DateTimeOffset.UtcNow);
        _executions.ListRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([execution]);
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>()).Returns(false);

        var job = CreateJob();
        var verified = await job.VerifyRecentExecutionsAsync();

        verified.ShouldBe(0);
    }

    [Fact]
    public async Task NoExecutionsReturnsZero()
    {
        _executions.ListRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);

        var job = CreateJob();
        (await job.VerifyRecentExecutionsAsync()).ShouldBe(0);
    }
}
