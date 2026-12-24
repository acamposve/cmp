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
/// Cobertura de handlers restantes (Doc 04 §6.2): selección de contexto, MFA
/// (verify/enroll), invitaciones con cupo, sesiones y logout.
/// </summary>
public class IdentityHandlerCoverageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static GlobalUser CreateActiveUser(PiiEncryptor encryptor)
    {
        var emailHash = encryptor.ComputeEmailHash("active@test.com");
        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);
        var key = keyManager.CreateUserKeyAsync(Guid.CreateVersion7()).GetAwaiter().GetResult();
        var userKey = keyManager.GetKeyAsync(key.KeyId).GetAwaiter().GetResult();
        var emailCiphertext = encryptor.Encrypt("active@test.com"u8.ToArray(), userKey);
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA")!;
        return GlobalUser.Register(UserId.New(), emailHash, emailCiphertext, key.KeyId, null, key.KeyId, passwordHash, Now);
    }

    private static GlobalUser CreateUserWithMembership(PiiEncryptor encryptor, Guid companyId)
    {
        var emailHash = encryptor.ComputeEmailHash("member@test.com");
        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);
        var key = keyManager.CreateUserKeyAsync(Guid.CreateVersion7()).GetAwaiter().GetResult();
        var userKey = keyManager.GetKeyAsync(key.KeyId).GetAwaiter().GetResult();
        var emailCiphertext = encryptor.Encrypt("member@test.com"u8.ToArray(), userKey);
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA")!;
        var user = GlobalUser.Register(UserId.New(), emailHash, emailCiphertext, key.KeyId, null, key.KeyId, passwordHash, Now);
        user.AddMembership(companyId, Now);
        return user;
    }

    [Fact]
    public async Task SelectContextWithSuspendedCompanyIsForbidden()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var user = CreateUserWithMembership(encryptor, companyId);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);
        var companies = Substitute.For<ICompaniesApi>();
        companies.GetStatusAsync(companyId, Arg.Any<CancellationToken>())
            .Returns(new CompanyStatusDto(companyId, "Suspended"));

        var handler = new SelectContextCommandHandler(users, sessions, Substitute.For<IJwtTokenService>(), companies, new FakeContextRoleResolver());
        var result = await handler.Handle(new SelectContextCommand(session.Id.Value, companyId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("company_not_active");
    }

    [Fact]
    public async Task SelectContextWithoutActiveMembershipIsForbidden()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var user = CreateUserWithMembership(encryptor, companyId);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);

        var handler = new SelectContextCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new SelectContextCommand(session.Id.Value, Guid.CreateVersion7()), CancellationToken.None);

        result.Error.Code.ShouldBe("membership_not_active");
    }

    [Fact]
    public async Task SelectContextWithInvalidSessionIsUnauthorized()
    {
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(Arg.Any<SessionId>(), Arg.Any<CancellationToken>()).Returns((UserSession?)null);

        var handler = new SelectContextCommandHandler(
            Substitute.For<IGlobalUserRepository>(), sessions, Substitute.For<IJwtTokenService>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new SelectContextCommand(Guid.CreateVersion7(), Guid.CreateVersion7()), CancellationToken.None);

        result.Error.Code.ShouldBe("session_invalid");
    }

    [Fact]
    public async Task VerifyMfaWithExpiredChallengeIsRejected()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        user.EnrollMfaFactor(MfaFactorType.EmailCode, SHA256.HashData("secret"u8), Now);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);
        var challenges = Substitute.For<IMfaChallengeStore>();
        challenges.GetAsync(user.Id.Value, "EmailCode", Arg.Any<CancellationToken>())
            .Returns(new MfaChallengeState(user.Id.Value, "EmailCode", SHA256.HashData("123456"u8.ToArray()), Now.AddMinutes(-1), 0));

        var handler = new VerifyMfaCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), challenges,
            Substitute.For<ITotpService>(), encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "EmailCode", "123456"), CancellationToken.None);

        result.Error.Code.ShouldBe("mfa_code_expired");
    }

    [Fact]
    public async Task VerifyMfaWithWrongCodeIncrementsAttempts()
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

        var handler = new VerifyMfaCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), store,
            Substitute.For<ITotpService>(), encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now), new FakeContextRoleResolver());

        var result = await handler.Handle(new VerifyMfaCommand(session.Id.Value, "EmailCode", "654321"), CancellationToken.None);

        result.Error.Code.ShouldBe("mfa_code_invalid");
        await store.Received(1).SaveAsync(
            Arg.Is<MfaChallengeState>(c => c.FailedAttempts == 1), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnrollMfaWithUnknownUserFails()
    {
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>()).Returns((GlobalUser?)null);

        var handler = new EnrollMfaCommandHandler(
            users, Substitute.For<ITotpService>(), new PiiEncryptor(new InMemorySecretVault()),
            Substitute.For<IUserKeyManager>(), new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new EnrollMfaCommand(Guid.CreateVersion7(), "Totp", null, null, null), CancellationToken.None);

        result.Error.Code.ShouldBe("user_not_found");
    }

    [Fact]
    public async Task CreateInvitationRejectsDuplicatePending()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var invitations = Substitute.For<IInvitationRepository>();
        invitations.HasPendingInvitationAsync(Arg.Any<Guid>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new CreateInvitationCommandHandler(
            Substitute.For<IGlobalUserRepository>(), invitations, Substitute.For<IUserQuotaProvider>(),
            encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new CreateInvitationCommand(Guid.CreateVersion7(), "invitee@test.com", "Member"), CancellationToken.None);

        result.Error.Code.ShouldBe("invitation_pending_exists");
    }

    [Fact]
    public async Task CreateInvitationBlocksWhenQuotaExceeded()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var invitations = Substitute.For<IInvitationRepository>();
        invitations.HasPendingInvitationAsync(Arg.Any<Guid>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(false);
        invitations.CountPendingAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(0);

        var users = Substitute.For<IGlobalUserRepository>();
        users.CountActiveMembersAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(5);

        var quota = Substitute.For<IUserQuotaProvider>();
        quota.GetUserQuotaLimitAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(1);

        var handler = new CreateInvitationCommandHandler(
            users, invitations, quota, encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now));

        var result = await handler.Handle(
            new CreateInvitationCommand(Guid.CreateVersion7(), "new@test.com", "Member"), CancellationToken.None);

        // Cupo agotado: 403 (Doc 04 §5.1, Doc 07 §6.1).
        result.Error.Code.ShouldBe("user_quota_exceeded");
    }

    [Fact]
    public async Task CancelInvitationWithUnknownIdFails()
    {
        var invitations = Substitute.For<IInvitationRepository>();
        invitations.GetByIdAsync(Arg.Any<InvitationId>(), Arg.Any<CancellationToken>()).Returns((Invitation?)null);

        var handler = new CancelInvitationCommandHandler(invitations, new FixedTimeClock(Now));
        var result = await handler.Handle(new CancelInvitationCommand(Guid.CreateVersion7()), CancellationToken.None);

        result.Error.Code.ShouldBe("invitation_not_found");
    }

    [Fact]
    public async Task LogoutRevokesSession()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var user = CreateActiveUser(encryptor);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);

        var handler = new LogoutCommandHandler(users, sessions, new FixedTimeClock(Now));
        var result = await handler.Handle(new LogoutCommand(session.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        session.IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task ListSessionsReturnsActiveSessions()
    {
        var sessionRepository = Substitute.For<IUserSessionRepository>();
        var userId = UserId.New();
        var session = typeof(UserSession)
            .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                [typeof(SessionId), typeof(UserId), typeof(DateTimeOffset)])!
            .Invoke([SessionId.New(), userId, Now]) as UserSession;

        sessionRepository.GetActiveByUserAsync(userId, Arg.Any<CancellationToken>()).Returns([session!]);

        var handler = new ListSessionsQueryHandler(sessionRepository);
        var result = await handler.Handle(new ListSessionsQuery(userId.Value), CancellationToken.None);

        result.Value.Count.ShouldBe(1);
        result.Value[0].SessionId.ShouldBe(session!.Id.Value);
    }
}
