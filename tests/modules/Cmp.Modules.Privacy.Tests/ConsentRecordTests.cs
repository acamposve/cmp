using Cmp.Modules.Privacy.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Privacy.Tests;

/// <summary>Pruebas del agregado ConsentRecord (Doc 13 §2.1, matriz U1–U4).</summary>
public sealed class ConsentRecordTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    // U1: otorgamiento completo.
    [Fact]
    public void GrantRecordsCompleteConsentData()
    {
        var origin = new ConsentOrigin("203.0.113.10", "cmp-test-agent");
        var consent = ConsentRecord.Grant(
            UserId, CompanyId, "terms.v1", LegalBasis.Consent, "terms-of-service@2026-01-15",
            origin, Now);

        consent.UserId.ShouldBe(UserId);
        consent.CompanyId.ShouldBe(CompanyId);
        consent.Purpose.ShouldBe("terms.v1");
        consent.LegalBasis.ShouldBe(LegalBasis.Consent);
        consent.TextVersion.ShouldBe("terms-of-service@2026-01-15");
        consent.GrantedAtUtc.ShouldBe(Now);
        consent.Origin.ShouldBe(origin);
        consent.Status.ShouldBe(ConsentStatus.Active);
        consent.RevokedAt.ShouldBeNull();
        consent.History.ShouldHaveSingleItem();
        consent.History[0].ToStatus.ShouldBe("Granted");
        consent.History[0].FromStatus.ShouldBeNull();
    }

    // U2: revocación sin borrar evidencia (constitution §16.2).
    [Fact]
    public void RevokeKeepsGrantRecordAndEvidenceIntact()
    {
        var evidenceId = Guid.CreateVersion7();
        var origin = new ConsentOrigin("203.0.113.10", "cmp-test-agent");
        var consent = ConsentRecord.Grant(
            UserId, null, "marketing.email", LegalBasis.Consent, "marketing@2026-02-01",
            origin, Now, evidenceDocumentId: evidenceId);

        consent.Revoke(Now.AddHours(2), "user.requested", new ConsentOrigin("198.51.100.5", "cmp-test-agent"));

        // Estado vigente actualizado...
        consent.Status.ShouldBe(ConsentStatus.Revoked);
        consent.RevokedAt.ShouldBe(Now.AddHours(2));

        // ...pero el otorgamiento, su TextVersion, origen y evidencia permanecen intactos.
        consent.GrantedAtUtc.ShouldBe(Now);
        consent.TextVersion.ShouldBe("marketing@2026-02-01");
        consent.Origin.ShouldBe(origin);
        consent.EvidenceDocumentId.ShouldBe(evidenceId);

        // La revocación es una INSERCIÓN en el historial (2 transiciones).
        consent.History.Count.ShouldBe(2);
        consent.History[1].ToStatus.ShouldBe("Revoked");
        consent.History[1].FromStatus.ShouldBe("Active");
        consent.History[1].ReasonCode.ShouldBe("user.requested");
    }

    // U3: historial append-only.
    [Fact]
    public void HistoryIsAppendOnlyAcrossTransitions()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            new ConsentOrigin(null, null), Now);

        var first = consent.History[0];
        consent.Revoke(Now.AddHours(1), "user.requested", new ConsentOrigin(null, null));
        var afterRevoke = consent.History[1];

        // Las transiciones previas no se modifican ni se eliminan.
        consent.History[0].ShouldBe(first);
        consent.History[1].TransitionId.ShouldNotBe(first.TransitionId);
        afterRevoke.OccurredAtUtc.ShouldBe(Now.AddHours(1));
    }

    // U4: re-otorgamiento tras revocación crea un registro NUEVO.
    [Fact]
    public void ReGrantAfterRevocationCreatesNewRecord()
    {
        var first = ConsentRecord.Grant(
            UserId, null, "marketing.email", LegalBasis.Consent, "marketing@2026-01-01",
            new ConsentOrigin(null, null), Now);
        first.Revoke(Now.AddHours(1), "user.requested", new ConsentOrigin(null, null));

        var second = ConsentRecord.Grant(
            UserId, null, "marketing.email", LegalBasis.Consent, "marketing@2026-06-01",
            new ConsentOrigin(null, null), Now.AddHours(2));

        second.Id.Value.ShouldNotBe(first.Id.Value);
        second.Status.ShouldBe(ConsentStatus.Active);
        second.History.ShouldHaveSingleItem();
        first.History.Count.ShouldBe(2);
    }

    // U2/validación: doble revocación falla.
    [Fact]
    public void DoubleRevokeThrows()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            new ConsentOrigin(null, null), Now);
        consent.Revoke(Now.AddHours(1), "user.requested", new ConsentOrigin(null, null));

        Should.Throw<InvalidOperationException>(() =>
            consent.Revoke(Now.AddHours(2), "user.requested", new ConsentOrigin(null, null)));
    }

    // Validación: revocación previa al otorgamiento.
    [Fact]
    public void RevokeBeforeGrantThrows()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            new ConsentOrigin(null, null), Now);

        Should.Throw<ArgumentException>(() =>
            consent.Revoke(Now.AddMinutes(-1), "user.requested", new ConsentOrigin(null, null)));
    }

    // Renovación de texto con consentimiento activo.
    [Fact]
    public void RenewAddsTransitionWithNewTextVersion()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            new ConsentOrigin(null, null), Now);

        consent.Renew("terms@2026-07-01", Now.AddMonths(6), new ConsentOrigin(null, null));

        consent.TextVersion.ShouldBe("terms@2026-01-15"); // el otorgamiento no cambia
        consent.History.Count.ShouldBe(2);
        consent.History[1].ToStatus.ShouldBe("Renewed");
        consent.History[1].TextVersion.ShouldBe("terms@2026-07-01");
    }

    // Renovación sobre revocado falla (regla 6: re-otorgamiento = registro nuevo).
    [Fact]
    public void RenewOnRevokedThrows()
    {
        var consent = ConsentRecord.Grant(
            UserId, null, "terms.v1", LegalBasis.Consent, "terms@2026-01-15",
            new ConsentOrigin(null, null), Now);
        consent.Revoke(Now.AddHours(1), "user.requested", new ConsentOrigin(null, null));

        Should.Throw<InvalidOperationException>(() =>
            consent.Renew("terms@2026-07-01", Now.AddMonths(6), new ConsentOrigin(null, null)));
    }
}
