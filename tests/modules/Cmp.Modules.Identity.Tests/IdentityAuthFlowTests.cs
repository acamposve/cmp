using System.Security.Cryptography;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Application.Handlers;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.Infrastructure;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// Cobertura de flujos completos (Doc 04 §6.2): login exitoso con tokens, MFA
/// enroll TOTP, aceptación de invitación y sesiones.
/// </user>
public class IdentityAuthFlowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static (GlobalUser User, InMemorySecretVault Vault) CreateActiveUserWithVault(PiiEncryptor encryptor)
    {
        var userId = UserId.New();
        var emailHash = encryptor.ComputeEmailHash("flow@test.com");
        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);
        var key = keyManager.CreateUserKeyAsync(userId.Value).GetAwaiter().GetResult();
        var userKey = keyManager.GetKeyAsync(key.KeyId).GetAwaiter().GetResult();
        var emailCiphertext = encryptor.Encrypt("flow@test.com"u8.ToArray(), userKey);
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA")!;
        var user = GlobalUser.Register(userId, emailHash, emailCiphertext, key.KeyId, null, key.KeyId, passwordHash, Now);
        return (user, vault);
    }

    private static GlobalUser CreateActiveUser(PiiEncryptor encryptor)
        => CreateActiveUserWithVault(encryptor).User;

    /// <summary>W4-T7b: el desafío MFA emite el token restringido mfa_challenge.</summary>
    private static IJwtTokenService ChallengeTokenService()
    {
        var tokens = Substitute.For<IJwtTokenService>();
        tokens.IssueMfaChallengeToken(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<DateTimeOffset>())
            .Returns(new MfaEnrollmentToken("challenge-token", Now.AddMinutes(5)));
        return tokens;
    }

    [Fact]
    public async Task LoginSuccessIssuesTokensAndOpensSession()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(user);

        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Verify(Arg.Any<string>(), Arg.Any<string>()).Returns(true);

        var tokenService = Substitute.For<IJwtTokenService>();
        tokenService.IssueContextualToken(Arg.Any<ContextualTokenRequest>())
            .Returns(new ContextualAccessToken("jwt-token", "kid", Now.AddMinutes(10)));

        var sessions = Substitute.For<IUserSessionRepository>();
        var refreshTokens = Substitute.For<IRefreshTokenRepository>();

        var handler = new LoginCommandHandler(
            users, sessions, refreshTokens, hasher, encryptor, Substitute.For<ILoginThrottle>(),
            Substitute.For<IMfaPolicy>(), tokenService, Substitute.For<IEmailCodeGenerator>(),
            Substitute.For<IMfaChallengeStore>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver(), new FixedTimeClock(Now));

        var result = await handler.Handle(new LoginCommand("flow@test.com", "correct", null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.AccessToken.ShouldBe("jwt-token");
        result.Value.RefreshToken.ShouldNotBeNull();
        result.Value.MfaRequired.ShouldBeFalse();
        await sessions.Received(1).AddAsync(Arg.Any<UserSession>(), Arg.Any<CancellationToken>());
        await refreshTokens.Received(1).AddAsync(Arg.Any<RefreshToken>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoginWithMfaEnrolledRequiresChallenge()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        user.EnrollMfaFactor(MfaFactorType.Totp, SHA256.HashData("secret"u8), Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(user);

        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Verify(Arg.Any<string>(), Arg.Any<string>()).Returns(true);

        var handler = new LoginCommandHandler(
            users, Substitute.For<IUserSessionRepository>(), Substitute.For<IRefreshTokenRepository>(),
            hasher, encryptor, Substitute.For<ILoginThrottle>(), Substitute.For<IMfaPolicy>(),
            ChallengeTokenService(), Substitute.For<IEmailCodeGenerator>(),
            Substitute.For<IMfaChallengeStore>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver(), new FixedTimeClock(Now));

        var result = await handler.Handle(new LoginCommand("flow@test.com", "correct", null), CancellationToken.None);

        result.Value.MfaRequired.ShouldBeTrue();
        result.Value.MfaChallengeType.ShouldBe("Totp");
        result.Value.AccessToken.ShouldBeNull();
        result.Value.MfaChallengeToken.ShouldBe("challenge-token");
        result.Value.SessionId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task LoginWithEmailCodeFactorGeneratesChallenge()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        user.EnrollMfaFactor(MfaFactorType.EmailCode, SHA256.HashData("secret"u8), Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(user);

        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Verify(Arg.Any<string>(), Arg.Any<string>()).Returns(true);

        var codes = Substitute.For<IEmailCodeGenerator>();
        codes.Generate().Returns(("123456", SHA256.HashData("123456"u8)));

        var store = Substitute.For<IMfaChallengeStore>();

        var handler = new LoginCommandHandler(
            users, Substitute.For<IUserSessionRepository>(), Substitute.For<IRefreshTokenRepository>(),
            hasher, encryptor, Substitute.For<ILoginThrottle>(), Substitute.For<IMfaPolicy>(),
            ChallengeTokenService(), codes, store, Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver(), new FixedTimeClock(Now));

        var result = await handler.Handle(new LoginCommand("flow@test.com", "correct", null), CancellationToken.None);

        result.Value.MfaRequired.ShouldBeTrue();
        await store.Received(1).SaveAsync(Arg.Any<MfaChallengeState>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnrollTotpFirstPhaseReturnsSecretWithoutEnrolling()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, vault) = CreateActiveUserWithVault(encryptor);
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var totp = Substitute.For<ITotpService>();
        totp.GenerateSecret().Returns("JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP");

        var keyManager = new UserKeyManager(vault);

        var handler = new EnrollMfaCommandHandler(
            users, totp, encryptor, keyManager, new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new EnrollMfaCommand(user.Id.Value, "Totp", null, null, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Enrolled.ShouldBeFalse();
        result.Value.TotpSecretBase32.ShouldBe("JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP");
    }

    [Fact]
    public async Task EnrollTotpWithValidCodeCompletesEnrollment()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, vault) = CreateActiveUserWithVault(encryptor);
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var totp = Substitute.For<ITotpService>();
        totp.Verify(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTimeOffset>()).Returns(true);

        var keyManager = new UserKeyManager(vault);

        // W4-T7b: la confirmación verifica contra la semilla pendiente de la
        // primera fase (la mostrada en el QR).
        var pending = new InMemoryPendingMfaEnrollmentStore();
        await pending.SaveAsync(user.Id.Value, "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP", Now.AddMinutes(10));

        var handler = new EnrollMfaCommandHandler(
            users, totp, encryptor, keyManager, pending, new FixedTimeClock(Now));

        var result = await handler.Handle(
            new EnrollMfaCommand(user.Id.Value, "Totp", "123456", null, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Enrolled.ShouldBeTrue();
        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.Complete);
    }

    [Fact]
    public async Task AcceptInvitationCreatesNewUserAndMembership()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var opaque = "invitation-opaque-token";
        var tokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));
        var invitation = Invitation.Create(
            companyId, encryptor.ComputeEmailHash("newuser@test.com"),
            encryptor.Encrypt("new@test.com"u8.ToArray(), new byte[32]), "uk-test",
            SHA256.HashData("invitation-opaque-token"u8.ToArray()), Now.AddDays(7), Now);

        var invitations = Substitute.For<IInvitationRepository>();
        invitations.GetByTokenHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(invitation);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns((GlobalUser?)null);

        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Hash(Arg.Any<string>()).Returns("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA");

        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);

        var handler = new AcceptInvitationCommandHandler(
            users, invitations, hasher, encryptor, keyManager, new FixedTimeClock(Now));

        var result = await handler.Handle(
            new AcceptInvitationCommand(opaque, "Password123!", "new@test.com"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        invitation.Status.ShouldBe(InvitationStatus.Accepted);
        result.Value.MembershipId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task SwitchContextWithValidMembershipIssuesToken()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var user = CreateActiveUser(encryptor);
        user.AddMembership(companyId, Now);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);
        var companies = Substitute.For<ICompaniesApi>();
        companies.GetStatusAsync(companyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(companyId, "Active"));

        var tokenService = Substitute.For<IJwtTokenService>();
        tokenService.IssueContextualToken(Arg.Any<ContextualTokenRequest>())
            .Returns(new ContextualAccessToken("ctx-jwt", "kid", Now.AddMinutes(10)));

        var handler = new SwitchContextCommandHandler(users, sessions, tokenService, companies, new FakeContextRoleResolver());
        var result = await handler.Handle(new SwitchContextCommand(session.Id.Value, companyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.AccessToken.ShouldBe("ctx-jwt");
    }

    [Fact]
    public async Task RevokeSessionRevokesUserSession()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new RevokeSessionCommandHandler(users, new FixedTimeClock(Now));
        var result = await handler.Handle(new RevokeSessionCommand(user.Id.Value, session.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        session.IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task RefreshWithValidTokenRotatesAndIssuesNewPair()
    {
        var opaque = "valid-refresh-token";
        var tokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));
        var sessionId = SessionId.New();
        var userId = UserId.New();
        var stored = new RefreshToken(SessionId.New(), sessionId, userId, tokenHash, Now.AddDays(7));

        var refreshTokens = Substitute.For<IRefreshTokenRepository>();
        refreshTokens.GetByTokenHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(stored);

        var session = typeof(UserSession)
            .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                [typeof(SessionId), typeof(UserId), typeof(DateTimeOffset)])!
            .Invoke([sessionId, userId, Now]) as UserSession;

        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(sessionId, Arg.Any<CancellationToken>()).Returns(session);

        var tokenService = Substitute.For<IJwtTokenService>();
        tokenService.IssueContextualToken(Arg.Any<ContextualTokenRequest>())
            .Returns(new ContextualAccessToken("new-jwt", "kid", Now.AddMinutes(10)));

        var handler = new RefreshTokenCommandHandler(
            Substitute.For<IGlobalUserRepository>(), sessions, refreshTokens, tokenService,
            Substitute.For<IOutboxWriter>(), Substitute.For<Cmp.BuildingBlocks.Application.IUnitOfWork>(), new FixedTimeClock(Now), new FakeContextRoleResolver());

        var result = await handler.Handle(new RefreshTokenCommand(opaque), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.AccessToken.ShouldBe("new-jwt");
        result.Value.RefreshToken.ShouldNotBe(opaque);
        stored.RotatedAt.ShouldNotBeNull();
        await refreshTokens.Received(1).AddAsync(Arg.Any<RefreshToken>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VerifyMfaWithValidEmailCodeIssuesToken()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        user.EnrollMfaFactor(MfaFactorType.EmailCode, SHA256.HashData("secret"u8), Now);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);

        var challenge = new MfaChallengeState(user.Id.Value, "EmailCode", SHA256.HashData("123456"u8), Now.AddMinutes(5), 0);
        var store = Substitute.For<IMfaChallengeStore>();
        store.GetAsync(user.Id.Value, "EmailCode", Arg.Any<CancellationToken>()).Returns(challenge);

        var tokenService = Substitute.For<IJwtTokenService>();
        tokenService.IssueContextualToken(Arg.Any<ContextualTokenRequest>())
            .Returns(new ContextualAccessToken("mfa-jwt", "kid", Now.AddMinutes(10)));

        var handler = new VerifyMfaCommandHandler(
            users, sessions, tokenService, store, Substitute.For<ITotpService>(),
            encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "EmailCode", "123456"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.AccessToken.ShouldBe("mfa-jwt");
        await store.Received(1).RemoveAsync(user.Id.Value, "EmailCode", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VerifyMfaLockedAfterMaxAttempts()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        user.EnrollMfaFactor(MfaFactorType.EmailCode, SHA256.HashData("secret"u8), Now);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);

        var challenge = new MfaChallengeState(user.Id.Value, "EmailCode", SHA256.HashData("123456"u8), Now.AddMinutes(5), 5);
        var store = Substitute.For<IMfaChallengeStore>();
        store.GetAsync(user.Id.Value, "EmailCode", Arg.Any<CancellationToken>()).Returns(challenge);

        var handler = new VerifyMfaCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), store, Substitute.For<ITotpService>(),
            encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "EmailCode", "123456"), CancellationToken.None);

        result.Error.Code.ShouldBe("mfa_locked");
    }

    [Fact]
    public async Task EnrollWebAuthnRequiresAttestation()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new EnrollMfaCommandHandler(
            users, Substitute.For<ITotpService>(), encryptor, Substitute.For<IUserKeyManager>(), new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new EnrollMfaCommand(user.Id.Value, "WebAuthn", null, null, null), CancellationToken.None);

        result.Error.Code.ShouldBe("webauthn_attestation_required");
    }

    [Fact]
    public async Task EnrollWebAuthnWithAttestationCompletes()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new EnrollMfaCommandHandler(
            users, Substitute.For<ITotpService>(), encryptor, Substitute.For<IUserKeyManager>(), new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new EnrollMfaCommand(user.Id.Value, "WebAuthn", null, "attestation-object", null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Enrolled.ShouldBeTrue();
        user.MfaEnrollmentState.ShouldBe(MfaEnrollmentState.Complete);
    }

    [Fact]
    public async Task EnrollMfaWithInvalidFactorTypeFails()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new EnrollMfaCommandHandler(
            users, Substitute.For<ITotpService>(), encryptor, Substitute.For<IUserKeyManager>(), new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new EnrollMfaCommand(user.Id.Value, "Sms", null, null, null), CancellationToken.None);

        result.Error.Code.ShouldBe("mfa_factor_invalid");
    }

    [Fact]
    public async Task CreateInvitationSuccessCreatesPendingInvitation()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();

        var invitations = Substitute.For<IInvitationRepository>();
        invitations.HasPendingInvitationAsync(Arg.Any<Guid>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(false);
        invitations.CountPendingAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(0);

        var users = Substitute.For<IGlobalUserRepository>();
        users.CountActiveMembersAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(0);

        var quota = Substitute.For<IUserQuotaProvider>();
        quota.GetUserQuotaLimitAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(10);

        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);

        var handler = new CreateInvitationCommandHandler(
            users, invitations, quota, encryptor, keyManager, new FixedTimeClock(Now));

        var result = await handler.Handle(
            new CreateInvitationCommand(companyId, "invitee@test.com", "Member"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe("Pending");
        await invitations.Received(1).AddAsync(Arg.Any<Invitation>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AcceptInvitationForExistingUserOnlyAddsMembership()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var (user, vault) = CreateActiveUserWithVault(encryptor);

        var opaque = "existing-user-invitation";
        var invitation = Invitation.Create(
            companyId, encryptor.ComputeEmailHash("flow@test.com"),
            encryptor.Encrypt("flow@test.com"u8.ToArray(), new byte[32]), "uk-test",
            SHA256.HashData("existing-user-invitation"u8.ToArray()), Now.AddDays(7), Now);

        var invitations = Substitute.For<IInvitationRepository>();
        invitations.GetByTokenHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(invitation);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(user);

        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Hash(Arg.Any<string>()).Returns("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA");

        var handler = new AcceptInvitationCommandHandler(
            users, invitations, hasher, encryptor, new UserKeyManager(vault), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new AcceptInvitationCommand(opaque, "Password123!", "flow@test.com"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        invitation.Status.ShouldBe(InvitationStatus.Accepted);
    }
}
