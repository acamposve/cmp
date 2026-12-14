using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Licenses.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Licenses.Tests;

/// <summary>
/// Pruebas unitarias del agregado License (Doc 07 §5.3, constitution §8.2/§11.8):
/// emisión, suspensión con Push Revocation, reactivación y revocación definitiva.
/// </summary>
public sealed class LicenseDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid SubscriptionId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();

    // ================================================================
    // U1: Activate → Active con evento LicenseActivated (constitution §8.2).
    // ================================================================
    [Fact]
    public void U1ActivateCreatesActiveLicenseWithEvent()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        license.Status.ShouldBe(LicenseStatus.Active);
        license.IssuedAt.ShouldBe(Now);
        license.SuspendedAt.ShouldBeNull();
        license.RevokedAt.ShouldBeNull();
        license.DomainEvents.OfType<LicenseActivatedDomainEvent>().ShouldNotBeEmpty();
    }

    // ================================================================
    // U2: Suspend desde Active → Suspended con evento de alta prioridad.
    // ================================================================
    [Fact]
    public void U2SuspendFromActiveSetsSuspended()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        license.Suspend("mora confirmada", Now.AddHours(1));

        license.Status.ShouldBe(LicenseStatus.Suspended);
        license.SuspendedAt.ShouldBe(Now.AddHours(1));
        license.SuspensionReason.ShouldBe("mora confirmada");
        var suspendedEvent = license.DomainEvents.OfType<LicenseSuspendedDomainEvent>().Single();
        suspendedEvent.CompanyId.ShouldBe(CompanyId);
        suspendedEvent.LicenseId.ShouldBe(license.Id.Value);
        suspendedEvent.SubscriptionId.ShouldBe(SubscriptionId);
        suspendedEvent.ProductId.ShouldBe(ProductId);
        suspendedEvent.Reason.ShouldBe("mora confirmada");
        suspendedEvent.OccurredAtUtc.ShouldBe(Now.AddHours(1));
    }

    // ================================================================
    // U3: Suspend sin motivo → error.
    // ================================================================
    [Fact]
    public void U3SuspendWithoutReasonFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        var act = () => license.Suspend(" ", Now);

        Should.Throw<ArgumentException>(act);
    }

    // ================================================================
    // U4: Suspend desde Revoked → error (revocación es terminal).
    // ================================================================
    [Fact]
    public void U4SuspendFromRevokedFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Revoke("fraude", Now.AddHours(1));

        var act = () => license.Suspend("mora", Now.AddHours(2));

        Should.Throw<InvalidOperationException>(act);
    }

    // ================================================================
    // U5: Reactivate desde Suspended → Active, limpia datos de suspensión.
    // ================================================================
    [Fact]
    public void U5ReactivateFromSuspendedRestoresActive()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Suspend("mora", Now.AddHours(1));

        license.Reactivate(Now.AddHours(2));

        license.Status.ShouldBe(LicenseStatus.Active);
        license.SuspendedAt.ShouldBeNull();
        license.SuspensionReason.ShouldBeNull();
        var reactivatedEvent = license.DomainEvents.OfType<LicenseReactivatedDomainEvent>().Single();
        reactivatedEvent.CompanyId.ShouldBe(CompanyId);
        reactivatedEvent.LicenseId.ShouldBe(license.Id.Value);
        reactivatedEvent.SubscriptionId.ShouldBe(SubscriptionId);
        reactivatedEvent.OccurredAtUtc.ShouldBe(Now.AddHours(2));
    }

    // ================================================================
    // U6: Reactivate desde Active → error.
    // ================================================================
    [Fact]
    public void U6ReactivateFromActiveFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        var act = () => license.Reactivate(Now.AddHours(1));

        Should.Throw<InvalidOperationException>(act);
    }

    // ================================================================
    // U7: Revoke → Revoked terminal con fecha y motivo.
    // ================================================================
    [Fact]
    public void U7RevokeSetsRevokedTerminalState()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        license.Revoke("fraude", Now.AddHours(1));

        license.Status.ShouldBe(LicenseStatus.Revoked);
        license.RevokedAt.ShouldBe(Now.AddHours(1));
        var revokedEvent = license.DomainEvents.OfType<LicenseRevokedDomainEvent>().Single();
        revokedEvent.CompanyId.ShouldBe(CompanyId);
        revokedEvent.LicenseId.ShouldBe(license.Id.Value);
        revokedEvent.SubscriptionId.ShouldBe(SubscriptionId);
        revokedEvent.ProductId.ShouldBe(ProductId);
        revokedEvent.Reason.ShouldBe("fraude");
        revokedEvent.OccurredAtUtc.ShouldBe(Now.AddHours(1));
    }

    // ================================================================
    // U8: Revoke doble → error (irreversible).
    // ================================================================
    [Fact]
    public void U8RevokeTwiceFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Revoke("fraude", Now.AddHours(1));

        var act = () => license.Revoke("otra vez", Now.AddHours(2));

        Should.Throw<InvalidOperationException>(act);
    }

    // ================================================================
    // U9: Revoke desde Suspended → permitido (escalada administrativa).
    // ================================================================
    [Fact]
    public void U9RevokeFromSuspendedIsAllowed()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Suspend("mora", Now.AddHours(1));

        license.Revoke("cierre definitivo", Now.AddHours(2));

        license.Status.ShouldBe(LicenseStatus.Revoked);
    }

    // ================================================================
    // U10: Suspend desde Suspended → error (idempotencia explícita).
    // ================================================================
    [Fact]
    public void U10SuspendTwiceFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Suspend("mora", Now.AddHours(1));

        var act = () => license.Suspend("otra vez", Now.AddHours(2));

        Should.Throw<InvalidOperationException>(act);
    }

    // ================================================================
    // U11: LicenseId.From rechaza Guid.Empty.
    // ================================================================
    [Fact]
    public void U11LicenseIdRejectsEmptyGuid()
    {
        Should.Throw<ArgumentException>(() => LicenseId.From(Guid.Empty));
    }

    // ================================================================
    // U12: Revoke sin motivo → error.
    // ================================================================
    [Fact]
    public void U12RevokeWithoutReasonFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        var act = () => license.Revoke("", Now);

        Should.Throw<ArgumentException>(act);
    }

    // ================================================================
    // U13: Reactivate desde Revoked → error (terminal).
    // ================================================================
    [Fact]
    public void U13ReactivateFromRevokedFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Revoke("fraude", Now.AddHours(1));

        var act = () => license.Reactivate(Now.AddHours(2));

        Should.Throw<InvalidOperationException>(act);
    }

    // ================================================================
    // U14: LicenseActivated es el único evento en la emisión (sin eventos
    // de suspensión en el nacimiento).
    // ================================================================
    [Fact]
    public void U14ActivateEmitsOnlyActivationEvent()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        license.DomainEvents.Count.ShouldBe(1);
        license.DomainEvents.Single().ShouldBeOfType<LicenseActivatedDomainEvent>();
    }

    // ================================================================
    // W3-T3: corte por expiración (Doc 07 §3.2 paso 3) — Active → Expired
    // con evento LicenseExpired y motivo de gracia vencida.
    // ================================================================
    [Fact]
    public void U15ExpireFromActiveSetsExpiredWithEvent()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);

        license.Expire(Now.AddHours(1));

        license.Status.ShouldBe(LicenseStatus.Expired);
        license.SuspensionReason.ShouldBe("grace_period_expired");
        var expiredEvent = license.DomainEvents.OfType<LicenseExpiredDomainEvent>().Single();
        expiredEvent.CompanyId.ShouldBe(CompanyId);
        expiredEvent.LicenseId.ShouldBe(license.Id.Value);
        expiredEvent.SubscriptionId.ShouldBe(SubscriptionId);
        expiredEvent.ProductId.ShouldBe(ProductId);
        expiredEvent.OccurredAtUtc.ShouldBe(Now.AddHours(1));
    }

    // ================================================================
    // W3-T3: Suspended → Expired (gracia vencida tras suspensión por mora).
    // ================================================================
    [Fact]
    public void U16ExpireFromSuspendedIsAllowed()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Suspend("mora", Now);

        license.Expire(Now.AddHours(1));

        license.Status.ShouldBe(LicenseStatus.Expired);
        license.SuspendedAt.ShouldBe(Now.AddHours(1));
    }

    // ================================================================
    // W3-T3: Expired y Revoked son terminales — no se expiran dos veces.
    // ================================================================
    [Fact]
    public void U16ExpireTwiceOrFromRevokedFails()
    {
        var license = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        license.Expire(Now);
        var act = () => license.Expire(Now.AddHours(1));
        act.ShouldThrow<InvalidOperationException>();

        var revoked = License.Activate(CompanyId, SubscriptionId, ProductId, Now);
        revoked.Revoke("fraude", Now);
        var actRevoked = () => revoked.Expire(Now.AddHours(1));
        actRevoked.ShouldThrow<InvalidOperationException>();
    }
}
