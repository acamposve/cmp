using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Privacy.Tests;

/// <summary>Pruebas del servicio de consentimientos (Doc 13 §2.1, §5.2).</summary>
public sealed class ConsentServiceTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    private readonly IConsentRepository _consents = Substitute.For<IConsentRepository>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    private ConsentService CreateService() => new(
        _consents, _audit, new FixedClock(Now), NullLogger<ConsentService>.Instance);

    [Fact]
    public async Task GrantPersistsConsentWithFullRecord()
    {
        var service = CreateService();
        var result = await service.GrantAsync(new GrantConsentCommand(
            UserId, CompanyId, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            "203.0.113.10", "cmp-test", null));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(ConsentStatus.Active);
        result.Value.TextVersion.ShouldBe("terms@2026-01-15");
        result.Value.History.ShouldHaveSingleItem();
        await _consents.Received(1).AddAsync(Arg.Any<ConsentRecord>(), Arg.Any<CancellationToken>());
        await _audit.Received(1).RecordAsync(Arg.Any<AuditEntryDraft>(), Arg.Any<CancellationToken>());
    }

    // Otorgamiento duplicado para la misma finalidad → 409 (regla 6).
    [Fact]
    public async Task GrantWithActiveConsentForSamePurposeConflicts()
    {
        _consents.GetActiveByUserAndPurposeAsync(UserId, "terms.v1", Arg.Any<CancellationToken>())
            .Returns(ConsentRecord.Grant(
                UserId, CompanyId, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
                new ConsentOrigin(null, null), Now));

        var service = CreateService();
        var result = await service.GrantAsync(new GrantConsentCommand(
            UserId, CompanyId, "terms.v1", LegalBasis.Consent, "terms@2026-01-15", null, null, null));

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Consent.AlreadyActive");
    }

    // U2/I6: revocación con evidencia intacta.
    [Fact]
    public async Task RevokeAddsTransitionAndKeepsGrantIntact()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "marketing.email", LegalBasis.Consent, "marketing@2026-02-01",
            new ConsentOrigin("203.0.113.10", "ua"), Now);
        _consents.GetByIdAsync(Arg.Any<ConsentId>(), Arg.Any<CancellationToken>()).Returns(consent);

        var service = CreateService();
        var result = await service.RevokeAsync(new RevokeConsentCommand(
            consent.Id.Value, UserId, "user.requested", null, null));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(ConsentStatus.Revoked);
        result.Value.GrantedAtUtc.ShouldBe(Now); // otorgamiento intacto
        result.Value.TextVersion.ShouldBe("marketing@2026-02-01");
        result.Value.History.Count.ShouldBe(2);
    }

    // Doble revocación → 409.
    [Fact]
    public async Task DoubleRevokeConflicts()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            new ConsentOrigin(null, null), Now);
        consent.Revoke(Now.AddHours(1), "user.requested", new ConsentOrigin(null, null));
        _consents.GetByIdAsync(Arg.Any<ConsentId>(), Arg.Any<CancellationToken>()).Returns(consent);

        var service = CreateService();
        var result = await service.RevokeAsync(new RevokeConsentCommand(
            consent.Id.Value, UserId, "user.requested", null, null));

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Consent.AlreadyRevoked");
    }

    // Consentimiento inexistente → 404.
    [Fact]
    public async Task UnknownConsentReturnsNotFound()
    {
        _consents.GetByIdAsync(Arg.Any<ConsentId>(), Arg.Any<CancellationToken>())
            .Returns((ConsentRecord?)null);

        var service = CreateService();
        var result = await service.RevokeAsync(new RevokeConsentCommand(
            Guid.CreateVersion7(), UserId, "user.requested", null, null));

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Consent.NotFound");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

/// <summary>Pruebas del PrivacySlaJob (Doc 13 §2.3 regla 2, matriz U6/I16).</summary>
public sealed class PrivacySlaJobTests
{
    private readonly IDataSubjectRequestRepository _requests = Substitute.For<IDataSubjectRequestRepository>();

    [Fact]
    public async Task CollectAlertsFlagsDueSoonAndOverdue()
    {
        var now = DateTimeOffset.UtcNow;
        // 24 días transcurridos de un plazo de 30 (80 %): próxima a vencer.
        var dueSoon = DataSubjectRequest.Submit(
            Guid.CreateVersion7(), null, DataSubjectRequestType.Access, now.AddDays(6), now.AddDays(-24));
        // 31 días transcurridos con plazo de 30: vencida.
        var overdue = DataSubjectRequest.Submit(
            Guid.CreateVersion7(), null, DataSubjectRequestType.Erasure, now.AddDays(-1), now.AddDays(-31));

        _requests.ListSlaAlertsAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new[] { dueSoon, overdue });

        var job = new PrivacySlaJob(_requests, NullLogger<PrivacySlaJob>.Instance);
        var alerts = await job.CollectAlertsAsync();

        alerts.Count.ShouldBe(2);
        alerts.ShouldContain(a => a.Phase == RequestSlaPhase.DueSoon);
        alerts.ShouldContain(a => a.Phase == RequestSlaPhase.Overdue);
    }

    [Fact]
    public async Task ResolvedRequestsProduceNoAlerts()
    {
        var now = DateTimeOffset.UtcNow;
        var resolved = DataSubjectRequest.Submit(
            Guid.CreateVersion7(), null, DataSubjectRequestType.Access, now.AddDays(30), now);
        resolved.Complete("Resuelta.", Guid.CreateVersion7(), now.AddDays(1));

        _requests.ListSlaAlertsAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new[] { resolved });

        var job = new PrivacySlaJob(_requests, NullLogger<PrivacySlaJob>.Instance);
        (await job.CollectAlertsAsync()).ShouldBeEmpty();
    }
}
