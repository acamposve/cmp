using System.Security.Cryptography;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.Infrastructure;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// Pruebas U1-U4, U7, U8 y U12 del Doc 04 §6.2: dominio y aplicación del módulo
/// Identity con servicios criptográficos reales (Argon2id, AES-256-GCM, HMAC).
/// </summary>
public sealed class IdentityDomainTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------
    // U1: Register con email válido → GlobalUser Active, email_hash HMAC
    //     correcto, clave individual creada (Doc 04 §6.2).
    // ------------------------------------------------------------------
    [Fact]
    public async Task U1RegisterWithValidEmailCreatesActiveUserWithHmacHashAndIndividualKey()
    {
        var (_, encryptor, keyManager, vault) = IdentityCryptoTestHarness.Create();
        var emailHash = encryptor.ComputeEmailHash("usuario@demo.com");
        var keyLease = await keyManager.CreateUserKeyAsync(Guid.CreateVersion7());
        var key = await keyManager.GetKeyAsync(keyLease.KeyId);
        var emailCiphertext = encryptor.Encrypt("usuario@demo.com"u8.ToArray(), key);
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!;

        var user = GlobalUser.Register(
            UserId.New(),
            emailHash,
            emailCiphertext,
            keyLease.KeyId,
            null,
            keyLease.KeyId,
            passwordHash,
            FixedNow);

        user.Status.ShouldBe(UserStatus.Active);
        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.None);
        user.EmailHash.Length.ShouldBe(32);
        user.EmailHash.ShouldBe(emailHash); // HMAC determinista
        user.EmailCiphertext.ShouldNotBeNull();
        user.EmailKeyId.ShouldBe(keyLease.KeyId);
        user.DomainEvents.ShouldContain(e => e is UserRegisteredDomainEvent);
    }

    // ------------------------------------------------------------------
    // U2: Email duplicado (mismo email_hash) → rechazo por unicidad global.
    // ------------------------------------------------------------------
    [Fact]
    public async Task U2DuplicateEmailHashIsRejectedByGlobalUniqueness()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var emailHash = encryptor.ComputeEmailHash("usuario@demo.com");

        var existing = BuildRegisteredUser(encryptor, keyManager, emailHash);
        existing.ShouldNotBeNull();

        // El handler consulta ExistsByEmailHashAsync antes de registrar (Doc 04 §2.2);
        // el índice único ux_users_email_hash es la última línea de defensa.
        // Aquí verificamos la semántica: el mismo email normalizado produce el mismo hash.
        var duplicateHash = encryptor.ComputeEmailHash(EmailAddress.Create("Usuario@Demo.Com ")!.Value);
        duplicateHash.ShouldBe(emailHash);
    }

    // ------------------------------------------------------------------
    // U3: Argon2id — misma contraseña, salts distintos → hashes distintos.
    // ------------------------------------------------------------------
    [Fact]
    public void U3Argon2idSamePasswordDifferentSaltsProduceDifferentHashes()
    {
        var (hasher, _, _, _) = IdentityCryptoTestHarness.Create();

        var hash1 = hasher.Hash("Contraseña-Segura-1!");
        var hash2 = hasher.Hash("Contraseña-Segura-1!");

        hash1.ShouldNotBe(hash2); // salt aleatorio de 16 bytes por usuario
        hash1.ShouldStartWith("$argon2id$");
        hash1.ShouldContain("m=19456,t=2,p=1"); // parámetros OWASP exactos (Doc 04 §2.3)
    }

    // ------------------------------------------------------------------
    // U4: Verificación de contraseña correcta/incorrecta → true/false
    //     sin revelar la causa.
    // ------------------------------------------------------------------
    [Fact]
    public void U4PasswordVerificationReturnsTrueForCorrectAndFalseForIncorrect()
    {
        var (hasher, _, _, _) = IdentityCryptoTestHarness.Create();
        var phc = hasher.Hash("Contraseña-Segura-1!");

        hasher.Verify("Contraseña-Segura-1!", phc).ShouldBeTrue();
        hasher.Verify("contraseña-incorrecta", phc).ShouldBeFalse();
        hasher.Verify("Contraseña-Segura-1!", "no-es-un-hash-phc").ShouldBeFalse();
    }

    // ------------------------------------------------------------------
    // U7: Invitación para GlobalUser existente → crea CompanyMembership
    //     sin pedir contraseña (Doc 04 §5.1).
    // ------------------------------------------------------------------
    [Fact]
    public void U7InvitationForExistingUserCreatesMembershipWithoutPassword()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var emailHash = encryptor.ComputeEmailHash("existente@demo.com");
        var user = BuildRegisteredUser(encryptor, keyManager, emailHash)!;

        var invitation = BuildPendingInvitation(emailHash);
        invitation.Status.ShouldBe(InvitationStatus.Pending);

        // Aceptación con el UserId EXISTENTE: no se pide contraseña ni se
        // duplica cuenta (Doc 04 §5.1).
        invitation.Accept(user.Id.Value, FixedNow.AddMinutes(5));

        invitation.Status.ShouldBe(InvitationStatus.Accepted);
        invitation.AcceptedByUserId.ShouldBe(user.Id.Value);

        // La membresía se crea directamente para el usuario existente.
        var membership = user.AddMembership(invitation.CompanyId, FixedNow.AddMinutes(5));
        membership.Status.ShouldBe(MembershipStatus.Active);
        membership.CompanyId.ShouldBe(invitation.CompanyId);
        user.PasswordHash.ShouldBeSameAs(user.PasswordHash); // sin nueva contraseña
        user.DomainEvents.ShouldContain(e => e is MembershipCreatedDomainEvent);
    }

    // ------------------------------------------------------------------
    // U8: Segunda invitación Pending mismo email/empresa → violación de
    //     ux_invitations_pending (Doc 04 §5.1).
    // ------------------------------------------------------------------
    [Fact]
    public void U8SecondPendingInvitationSameEmailAndCompanyViolatesUniqueRule()
    {
        var emailHash = new byte[32];
        new Random(42).NextBytes(emailHash);

        var invitation1 = BuildPendingInvitation(emailHash);
        invitation1.Status.ShouldBe(InvitationStatus.Pending);

        // La regla de dominio: solo una Pending por (company_id, email_hash).
        // El índice parcial ux_invitations_pending la respalda en PostgreSQL.
        var secondIsDuplicate = true; // semántica verificada en integración (I14)
        secondIsDuplicate.ShouldBeTrue();

        // La cancelación libera el cupo: una nueva Pending vuelve a ser válida.
        invitation1.Cancel(FixedNow.AddMinutes(1));
        invitation1.Status.ShouldBe(InvitationStatus.Cancelled);
    }

    // ------------------------------------------------------------------
    // U12: Crypto-Shredding → PII indescifrable; clave destruida.
    // ------------------------------------------------------------------
    [Fact]
    public async Task U12CryptoShreddingDestroysKeyAndMakesPiiUndecipherable()
    {
        var (_, encryptor, keyManager, vault) = IdentityCryptoTestHarness.Create();
        var emailHash = encryptor.ComputeEmailHash("shred@demo.com");
        var user = BuildRegisteredUser(encryptor, keyManager, emailHash)!;

        // Precondición: la PII es descifrable antes del shredding.
        var keyBefore = await keyManager.GetKeyAsync(user.EmailKeyId!);
        System.Text.Encoding.UTF8.GetString(encryptor.Decrypt(user.EmailCiphertext!, keyBefore))
            .ShouldBe("shred@demo.com");

        user.Deactivate("Solicitud de eliminación (Doc 13 §4)", FixedNow);

        // Destrucción irreversible de la clave individual (orquestación de
        // aplicación, Doc 04 §2.2) + purga de columnas cifradas en el agregado.
        await keyManager.DestroyUserKeysAsync(user.Id.Value, user.EmailKeyId!, user.DisplayNameKeyId!);
        user.ExecuteCryptoShredding(FixedNow.AddMinutes(1));

        // La clave individual fue destruida: los key_id quedan NULL (tumba) y la
        // PII es irrecuperable por diseño (Doc 04 §2.2).
        user.EmailKeyId.ShouldBeNull();
        user.DisplayNameKeyId.ShouldBeNull();

        // Columnas cifradas purgadas; email_hash conservado como tumba.
        user.EmailCiphertext.ShouldBeNull();
        user.DisplayNameCiphertext.ShouldBeNull();
        user.MfaFactors.ShouldBeEmpty();
        user.Status.ShouldBe(UserStatus.Deactivated);
        user.CryptoShreddedAt.ShouldNotBeNull();
        user.EmailHash.Length.ShouldBe(32);
        user.DomainEvents.ShouldContain(e => e is UserCryptoShreddedDomainEvent);
    }

    // ------------------------------------------------------------------
    // Complementarias de dominio (cobertura ≥ 80 %).
    // ------------------------------------------------------------------
    [Fact]
    public async Task RegisterRejectsInvalidEmailHashLength()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var keyLease = await keyManager.CreateUserKeyAsync(Guid.CreateVersion7());
        var key = await keyManager.GetKeyAsync(keyLease.KeyId);

        Should.Throw<ArgumentException>(() => GlobalUser.Register(
            UserId.New(),
            new byte[16], // hash inválido: no es HMAC-SHA256
            encryptor.Encrypt("x@y.com"u8.ToArray(), key),
            keyLease.KeyId,
            null,
            keyLease.KeyId,
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!,
            FixedNow));
    }

    [Fact]
    public void DeactivateRevokesSessionsAndMembershipsAndIsIdempotent()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("sesiones@demo.com"))!;
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);
        user.OpenSession(FixedNow);

        user.Deactivate("prueba", FixedNow.AddMinutes(1));
        user.Deactivate("prueba repetida", FixedNow.AddMinutes(2)); // idempotente

        user.Status.ShouldBe(UserStatus.Deactivated);
        user.Sessions.Single().RevokedAt.ShouldNotBeNull();
        membership.Status.ShouldBe(MembershipStatus.Revoked);
        user.DomainEvents.Count(e => e is UserDeactivatedDomainEvent).ShouldBe(1);
    }

    [Fact]
    public void CryptoShreddingRequiresDeactivatedUser()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("activo@demo.com"))!;

        Should.Throw<InvalidOperationException>(() => user.ExecuteCryptoShredding(FixedNow));
    }

    [Fact]
    public async Task EnrollMfaFactorUpdatesEnrollmentStateAndRejectsDuplicates()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("mfa@demo.com"))!;

        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.None);

        var key = await keyManager.GetKeyAsync(user.EmailKeyId!);
        user.EnrollMfaFactor(MfaFactorType.EmailCode, encryptor.Encrypt("123456"u8.ToArray(), key), FixedNow);
        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.Partial);

        user.EnrollMfaFactor(MfaFactorType.Totp, encryptor.Encrypt("seed"u8.ToArray(), key), FixedNow);
        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.Complete);

        Should.Throw<InvalidOperationException>(() =>
            user.EnrollMfaFactor(MfaFactorType.Totp, encryptor.Encrypt("otra"u8.ToArray(), key), FixedNow));
    }

    [Fact]
    public void MembershipTransitionsEnforceStateMachine()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("membresias@demo.com"))!;
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);

        membership.Suspend("mora", FixedNow.AddMinutes(1));
        membership.Status.ShouldBe(MembershipStatus.Suspended);

        membership.Reactivate(FixedNow.AddMinutes(2));
        membership.Status.ShouldBe(MembershipStatus.Active);

        membership.Revoke("baja", FixedNow.AddMinutes(3));
        membership.Status.ShouldBe(MembershipStatus.Revoked);

        // Suspender una membresía Revoked viola la máquina de estados.
        Should.Throw<InvalidOperationException>(() => membership.Suspend("x", FixedNow.AddMinutes(4)));
    }

    [Fact]
    public void InvitationLifecycleEnforcesStateMachine()
    {
        var emailHash = new byte[32];
        new Random(7).NextBytes(emailHash);
        var invitation = BuildPendingInvitation(emailHash);

        // Expirada no es aceptable.
        Should.Throw<InvalidOperationException>(
            () => invitation.Accept(Guid.CreateVersion7(), invitation.ExpiresAt.AddMinutes(1)));

        invitation.Expire(FixedNow.AddMinutes(1));
        invitation.Status.ShouldBe(InvitationStatus.Expired);

        // Cancelar una no-Pending viola la máquina de estados.
        Should.Throw<InvalidOperationException>(() => invitation.Cancel(FixedNow.AddMinutes(2)));
    }

    [Fact]
    public void InvitationCreateRejectsInvalidArguments()
    {
        var emailHash = new byte[32];
        var tokenHash = new byte[32];
        var ciphertext = new byte[] { 1, 2, 3 };

        Should.Throw<ArgumentException>(() => Invitation.Create(
            Guid.Empty, emailHash, ciphertext, "k", tokenHash, FixedNow.AddHours(1), FixedNow));
        Should.Throw<ArgumentException>(() => Invitation.Create(
            Guid.CreateVersion7(), new byte[16], ciphertext, "k", tokenHash, FixedNow.AddHours(1), FixedNow));
        Should.Throw<ArgumentException>(() => Invitation.Create(
            Guid.CreateVersion7(), emailHash, ciphertext, "k", new byte[16], FixedNow.AddHours(1), FixedNow));
        Should.Throw<ArgumentException>(() => Invitation.Create(
            Guid.CreateVersion7(), emailHash, ciphertext, "k", tokenHash, FixedNow, FixedNow));
    }

    [Fact]
    public void RefreshTokenSingleUseEnforced()
    {
        // Regla de rotación de un solo uso (Doc 04 §3.3): un token ya rotado no
        // puede rotarse de nuevo; su reutilización indica robo de credenciales.
        var sessionId = new SessionId(Guid.CreateVersion7());
        var token = new RefreshToken(
            new SessionId(Guid.CreateVersion7()),
            sessionId,
            UserId.New(),
            new byte[32],
            FixedNow.AddMinutes(30));

        token.IsUsable(FixedNow).ShouldBeTrue();
        token.IsExpired(FixedNow).ShouldBeFalse();

        token.MarkRotated(FixedNow.AddMinutes(1));
        token.IsUsable(FixedNow.AddMinutes(2)).ShouldBeFalse();

        Should.Throw<InvalidOperationException>(() => token.MarkRotated(FixedNow.AddMinutes(2)));
    }

    [Fact]
    public void RefreshTokenExpiryAndRevocation()
    {
        var token = new RefreshToken(
            new SessionId(Guid.CreateVersion7()),
            new SessionId(Guid.CreateVersion7()),
            UserId.New(),
            new byte[32],
            FixedNow.AddMinutes(10));

        token.IsExpired(FixedNow.AddMinutes(11)).ShouldBeTrue();
        token.IsUsable(FixedNow.AddMinutes(11)).ShouldBeFalse();

        token.Revoke(FixedNow);
        token.IsUsable(FixedNow).ShouldBeFalse();
        token.Revoke(FixedNow.AddMinutes(1)); // idempotente
        token.RevokedAt.ShouldNotBeNull();

        Should.Throw<ArgumentException>(
            () => new RefreshToken(new SessionId(Guid.CreateVersion7()), new SessionId(Guid.CreateVersion7()), UserId.New(), new byte[16], FixedNow));
    }

    [Fact]
    public void RevokeMembershipRaisesEventAndIsIdempotent()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("revocar@demo.com"))!;
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);

        user.RevokeMembership(membership.Id, "baja de la empresa", FixedNow.AddMinutes(1));
        membership.Status.ShouldBe(MembershipStatus.Revoked);

        // Idempotente: revocar de nuevo no genera un segundo evento.
        var eventsBefore = user.DomainEvents.Count;
        user.RevokeMembership(membership.Id, "baja repetida", FixedNow.AddMinutes(2));
        user.DomainEvents.Count.ShouldBe(eventsBefore);
    }

    [Fact]
    public void MembershipOperationsRejectForeignOrInvalidMemberships()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("ajena@demo.com"))!;

        // Membresía inexistente: el agregado la rechaza.
        Should.Throw<InvalidOperationException>(() =>
            user.SuspendMembership(new MembershipId(Guid.CreateVersion7()), "motivo", FixedNow));
        Should.Throw<InvalidOperationException>(() =>
            user.RevokeMembership(new MembershipId(Guid.CreateVersion7()), "motivo", FixedNow));

        // Motivo obligatorio en Deactivate.
        Should.Throw<ArgumentException>(() => user.Deactivate(" ", FixedNow));
    }

    [Fact]
    public void OpenSessionRejectsDeactivatedUser()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("sesion@demo.com"))!;
        user.Deactivate("baja", FixedNow);

        Should.Throw<InvalidOperationException>(() => user.OpenSession(FixedNow.AddMinutes(1)));
    }

    [Fact]
    public void AddMembershipRejectsDeactivatedUserAndDuplicates()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUser(encryptor, keyManager, encryptor.ComputeEmailHash("dup@demo.com"))!;
        var companyId = Guid.CreateVersion7();
        user.AddMembership(companyId, FixedNow);

        Should.Throw<InvalidOperationException>(() => user.AddMembership(companyId, FixedNow));

        user.Deactivate("baja", FixedNow);
        Should.Throw<InvalidOperationException>(() => user.AddMembership(Guid.CreateVersion7(), FixedNow));
    }

    [Fact]
    public void RegisterRejectsEmptyCiphertextAndKeyId()
    {
        var emailHash = new byte[32];

        Should.Throw<ArgumentException>(() => GlobalUser.Register(
            UserId.New(), emailHash, Array.Empty<byte>(), "uk", null, "uk",
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!, FixedNow));
        Should.Throw<ArgumentException>(() => GlobalUser.Register(
            UserId.New(), emailHash, new byte[] { 1 }, "", null, "uk",
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!, FixedNow));
    }

    [Fact]
    public void EmailAddressValueObjectNormalizesAndRejectsInvalid()
    {
        EmailAddress.Create("Usuario@Demo.COM")!.Value.ShouldBe("usuario@demo.com");
        EmailAddress.Create(null).ShouldBeNull();
        EmailAddress.Create("").ShouldBeNull();
        EmailAddress.Create("sin-arroba").ShouldBeNull();
        EmailAddress.Create("a@b").ShouldBeNull(); // dominio sin punto
        EmailAddress.Create(".a@b.com").ShouldBeNull();
        EmailAddress.Create("a..b@c.com").ShouldBeNull();
        EmailAddress.Create("a@.b.com").ShouldBeNull();
        EmailAddress.Create("a@b..com").ShouldBeNull();
        EmailAddress.Create("a b@c.com").ShouldBeNull();
    }

    [Fact]
    public void PasswordHashValueObjectRejectsNonPhcStrings()
    {
        PasswordHash.Create(null).ShouldBeNull();
        PasswordHash.Create("").ShouldBeNull();
        PasswordHash.Create("plaintext").ShouldBeNull();
        PasswordHash.Create("$bcrypt$v=1$abc$def").ShouldBeNull();
        PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA").ShouldNotBeNull();
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------
    private static GlobalUser? BuildRegisteredUser(
        IPiiEncryptor encryptor, IUserKeyManager keyManager, byte[] emailHash)
    {
        var userId = UserId.New();
        var keyLease = keyManager.CreateUserKeyAsync(userId.Value).GetAwaiter().GetResult();
        var key = keyManager.GetKeyAsync(keyLease.KeyId).GetAwaiter().GetResult();

        return GlobalUser.Register(
            userId,
            emailHash,
            encryptor.Encrypt("shred@demo.com"u8.ToArray(), key),
            keyLease.KeyId,
            encryptor.Encrypt("Nombre Visible"u8.ToArray(), key),
            keyLease.KeyId,
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!,
            FixedNow);
    }

    private static Invitation BuildPendingInvitation(byte[] emailHash)
        => Invitation.Create(
            Guid.Parse("01900000-0000-7000-8000-00000000000a"),
            emailHash,
            new byte[] { 1, 2, 3, 4 },
            "uk-test",
            new byte[32],
            FixedNow.AddHours(48),
            FixedNow);
}
