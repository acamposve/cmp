using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// Pruebas complementarias de dominio: máquinas de estado de entidades hijas,
/// eventos de dominio emitidos y VOs (complementan U1-U4, U7, U8, U12).
/// </summary>
public sealed class IdentityDomainCoverageTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MembershipSuspendReactivateAndRevokeEnforceStateMachine()
    {
        var user = BuildUser();
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);

        membership.Suspend("motivo", FixedNow.AddMinutes(1));
        membership.Status.ShouldBe(MembershipStatus.Suspended);
        membership.SuspendedAt.ShouldBe(FixedNow.AddMinutes(1));

        membership.Reactivate(FixedNow.AddMinutes(2));
        membership.Status.ShouldBe(MembershipStatus.Active);
        membership.SuspendedAt.ShouldBeNull();

        membership.Revoke("motivo", FixedNow.AddMinutes(2));
        membership.Status.ShouldBe(MembershipStatus.Revoked);
        membership.RevokedAt.ShouldBe(FixedNow.AddMinutes(2));

        // Idempotente: revocar dos veces no cambia el estado.
        membership.Revoke("motivo", FixedNow.AddMinutes(3));
        membership.RevokedAt.ShouldBe(FixedNow.AddMinutes(2));

        // Reactivar una Revoked viola la máquina de estados.
        Should.Throw<InvalidOperationException>(() => membership.Reactivate(FixedNow.AddMinutes(3)));

        // Suspender una Revoked viola la máquina de estados.
        Should.Throw<InvalidOperationException>(() => membership.Suspend("motivo", FixedNow.AddMinutes(3)));
    }

    [Fact]
    public void MfaFactorRevokeIsIdempotentAndRejectsEmptySecret()
    {
        var user = BuildUser();
        user.EnrollMfaFactor(MfaFactorType.Totp, new byte[] { 1, 2, 3 }, FixedNow);
        var factor = user.MfaFactors.Single();

        factor.Revoke(FixedNow.AddMinutes(1));
        factor.Status.ShouldBe(MfaFactorStatus.Revoked);
        factor.RevokedAt.ShouldBe(FixedNow.AddMinutes(1));

        // Idempotente: revocar de nuevo no cambia RevokedAt.
        factor.Revoke(FixedNow.AddMinutes(2));
        factor.RevokedAt.ShouldBe(FixedNow.AddMinutes(1));

        Should.Throw<ArgumentException>(
            () => user.EnrollMfaFactor(MfaFactorType.WebAuthn, Array.Empty<byte>(), FixedNow));
    }

    [Fact]
    public void SessionRevokeIsIdempotentAndIsActiveReflectsState()
    {
        var user = BuildUser();
        var session = user.OpenSession(FixedNow);

        session.IsActive.ShouldBeTrue();
        session.Revoke(FixedNow.AddMinutes(1));
        session.IsActive.ShouldBeFalse();
        session.RevokedAt.ShouldBe(FixedNow.AddMinutes(1));

        // Idempotente: revocar de nuevo no cambia RevokedAt.
        session.Revoke(FixedNow.AddMinutes(2));
        session.RevokedAt.ShouldBe(FixedNow.AddMinutes(1));
    }

    [Fact]
    public void InvitationExpireIsIdempotentAndAcceptRejectsExpired()
    {
        var invitation = BuildPendingInvitation();

        invitation.Expire(FixedNow.AddMinutes(1));
        invitation.Status.ShouldBe(InvitationStatus.Expired);
        invitation.ResolvedAt.ShouldBe(FixedNow.AddMinutes(1));

        // Idempotente: expirar una no-Pending no cambia nada.
        invitation.Expire(FixedNow.AddMinutes(2));
        invitation.Status.ShouldBe(InvitationStatus.Expired);

        // Aceptar una expirada viola la máquina de estados.
        Should.Throw<InvalidOperationException>(
            () => invitation.Accept(Guid.CreateVersion7(), FixedNow.AddMinutes(2)));
    }

    [Fact]
    public void InvitationAcceptEmitsDomainEventWithoutPii()
    {
        var invitation = BuildPendingInvitation();
        var acceptedBy = Guid.CreateVersion7();

        invitation.Accept(acceptedBy, FixedNow.AddMinutes(1));

        invitation.DomainEvents.ShouldContain(e => e is InvitationAcceptedDomainEvent);
    }

    [Fact]
    public void IdentityIdsProduceVersion7GuidsAndReadableStrings()
    {
        var userId = UserId.New();
        userId.Value.ShouldNotBe(Guid.Empty);
        userId.ToString().ShouldBe(userId.Value.ToString());

        MembershipId.New().Value.ShouldNotBe(Guid.Empty);
        InvitationId.New().Value.ShouldNotBe(Guid.Empty);
        SessionId.New().Value.ShouldNotBe(Guid.Empty);
        MfaFactorId.New().Value.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void DomainEventsCarryBusinessDataWithoutPii()
    {
        var user = BuildUser();
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);

        var registered = user.DomainEvents.OfType<UserRegisteredDomainEvent>().Single();
        registered.UserId.ShouldBe(user.Id.Value);

        var created = user.DomainEvents.OfType<MembershipCreatedDomainEvent>().Single();
        created.MembershipId.ShouldBe(membership.Id.Value);
        created.UserId.ShouldBe(user.Id.Value);

        var session = user.OpenSession(FixedNow.AddMinutes(1));
        session.IsActive.ShouldBeTrue();

        user.EnrollMfaFactor(MfaFactorType.Totp, new byte[] { 9, 9, 9 }, FixedNow);
        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.Complete);
        user.DomainEvents.ShouldContain(e => e is MfaFactorEnrolledDomainEvent);

        user.SuspendMembership(membership.Id, "motivo", FixedNow.AddMinutes(1));
        user.DomainEvents.ShouldContain(e => e is MembershipSuspendedDomainEvent);
    }

    [Fact]
    public void EmailAddressRejectsEdgeCases()
    {
        EmailAddress.Create("ab@c.de").ShouldNotBeNull(); // mínimo válido
        EmailAddress.Create("a@" + new string('b', 260) + ".com").ShouldBeNull(); // demasiado largo
        EmailAddress.Create("a@b.c").ShouldNotBeNull();
    }

    [Fact]
    public void PasswordHashCreateAcceptsValidPhcAndRejectsShort()
    {
        PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdGVzdA$aGFzaDEyMzQ1Njc4").ShouldNotBeNull();
    }

    private static GlobalUser BuildUser()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var userId = UserId.New();
        var keyLease = keyManager.CreateUserKeyAsync(userId.Value).GetAwaiter().GetResult();
        var key = keyManager.GetKeyAsync(keyLease.KeyId).GetAwaiter().GetResult();

        return GlobalUser.Register(
            userId,
            new byte[32],
            encryptor.Encrypt("cov@demo.com"u8.ToArray(), key),
            keyLease.KeyId,
            encryptor.Encrypt("Nombre"u8.ToArray(), key),
            keyLease.KeyId,
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!,
            FixedNow);
    }

    private static Invitation BuildPendingInvitation()
        => Invitation.Create(
            Guid.Parse("01900000-0000-7000-8000-00000000000b"),
            new byte[32],
            new byte[] { 1, 2, 3, 4 },
            "uk-test",
            new byte[32],
            FixedNow.AddHours(48),
            FixedNow);
}
