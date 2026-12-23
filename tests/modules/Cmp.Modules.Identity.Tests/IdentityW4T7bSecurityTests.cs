using System.Security.Cryptography;
using Cmp.Modules.Authorization.PublicApi;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Application.Handlers;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.Infrastructure;
using Cmp.Modules.Identity.Infrastructure.Auth;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// W4-T7b (constitution §21.4): remediación de los defectos de Identity hallados
/// en W4-T7 — claim role, directorio de administradores de plataforma
/// (fail-closed), desafío MFA de punta a punta, inscripción TOTP con semilla
/// pendiente y ligado de sesión al titular del Bearer.
/// </summary>
public class IdentityW4T7bSecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static (GlobalUser User, InMemorySecretVault Vault) CreateUser(PiiEncryptor encryptor, string email)
    {
        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);
        var userId = UserId.New();
        var key = keyManager.CreateUserKeyAsync(userId.Value).GetAwaiter().GetResult();
        var userKey = keyManager.GetKeyAsync(key.KeyId).GetAwaiter().GetResult();
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA")!;
        var user = GlobalUser.Register(
            userId, encryptor.ComputeEmailHash(email), encryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(email), userKey),
            key.KeyId, encryptor.Encrypt("Nombre Visible"u8.ToArray(), userKey), key.KeyId, passwordHash, Now);
        return (user, vault);
    }

    private static IJwtTokenService RecordingTokens(List<ContextualTokenRequest> issued)
    {
        var tokens = Substitute.For<IJwtTokenService>();
        tokens.IssueContextualToken(Arg.Do<ContextualTokenRequest>(issued.Add))
            .Returns(new ContextualAccessToken("jwt", "kid", Now.AddMinutes(10)));
        tokens.IssueMfaChallengeToken(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<DateTimeOffset>())
            .Returns(new MfaEnrollmentToken("challenge-token", Now.AddMinutes(5)));
        tokens.IssueMfaEnrollmentToken(Arg.Any<Guid>(), Arg.Any<DateTimeOffset>())
            .Returns(new MfaEnrollmentToken("enrollment-token", Now.AddMinutes(5)));
        return tokens;
    }

    private static LoginCommandHandler LoginHandler(
        GlobalUser user, PiiEncryptor encryptor, IJwtTokenService tokens, IContextRoleResolver resolver,
        IMfaChallengeStore? challenges = null, IUserSessionRepository? sessions = null)
    {
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(user);
        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Verify(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        var companies = Substitute.For<ICompaniesApi>();
        companies.GetStatusAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => new CompanyStatusDto(ci.Arg<Guid>(), "Active"));

        return new LoginCommandHandler(
            users, sessions ?? Substitute.For<IUserSessionRepository>(), Substitute.For<IRefreshTokenRepository>(),
            hasher, encryptor, Substitute.For<ILoginThrottle>(), new DefaultMfaPolicy(), tokens,
            Substitute.For<IEmailCodeGenerator>(), challenges ?? new InMemoryMfaChallengeStore(),
            companies, resolver, new FixedTimeClock(Now));
    }

    // ================================================================
    // Claim role y directorio de administradores de plataforma.
    // ================================================================

    [Fact]
    public async Task SelfRegisteredUserWithoutMembershipsIsNeverPlatformAdmin()
    {
        // Antes: "sin membresías" ⇒ CMP Admin Full. Un registro anónimo (POST
        // /users) obtenía así el rol máximo de plataforma.
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, _) = CreateUser(encryptor, "anon@test.com");
        var issued = new List<ContextualTokenRequest>();

        var result = await LoginHandler(user, encryptor, RecordingTokens(issued), new FakeContextRoleResolver())
            .Handle(new LoginCommand("anon@test.com", "pwd", null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.MfaRequired.ShouldBeFalse();
        issued.ShouldHaveSingleItem().Role.ShouldBe(ContextRoles.LeastPrivilege);
    }

    [Fact]
    public async Task DirectoryPlatformAdminMustEnrollStrongMfaBeforeAnyToken()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, _) = CreateUser(encryptor, "admin@test.com");
        var issued = new List<ContextualTokenRequest>();
        var sessions = Substitute.For<IUserSessionRepository>();

        var result = await LoginHandler(
                user, encryptor, RecordingTokens(issued), new FakeContextRoleResolver("CMP Admin Full"), sessions: sessions)
            .Handle(new LoginCommand("admin@test.com", "pwd", null), CancellationToken.None);

        result.Value.MfaRequired.ShouldBeTrue();
        result.Value.MfaEnrollmentToken.ShouldBe("enrollment-token");
        result.Value.SessionId.ShouldNotBe(Guid.Empty);
        result.Value.AccessToken.ShouldBeNull();
        issued.ShouldBeEmpty();
        await sessions.Received(1).AddAsync(Arg.Any<UserSession>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CompanyLoginCarriesMembershipRoleNotMembershipStatus()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, _) = CreateUser(encryptor, "member@test.com");
        var companyId = Guid.CreateVersion7();
        user.AddMembership(companyId, Now);
        var issued = new List<ContextualTokenRequest>();

        var result = await LoginHandler(user, encryptor, RecordingTokens(issued), new FakeContextRoleResolver(null, "Manager"))
            .Handle(new LoginCommand("MEMBER@test.com ", "pwd", companyId), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        issued.ShouldHaveSingleItem().Role.ShouldBe("Manager");
        result.Value.Memberships.ShouldHaveSingleItem().Role.ShouldBe("Manager");
    }

    [Fact]
    public async Task TotpChallengeIsRecordedAndReturnsRestrictedTokenAndMemberships()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, _) = CreateUser(encryptor, "totp@test.com");
        user.AddMembership(Guid.CreateVersion7(), Now);
        user.EnrollMfaFactor(MfaFactorType.Totp, SHA256.HashData("secret"u8), Now);
        var challenges = new InMemoryMfaChallengeStore();

        var result = await LoginHandler(user, encryptor, RecordingTokens([]), new FakeContextRoleResolver(), challenges)
            .Handle(new LoginCommand("totp@test.com", "pwd", null), CancellationToken.None);

        result.Value.MfaRequired.ShouldBeTrue();
        result.Value.MfaChallengeToken.ShouldBe("challenge-token");
        result.Value.Memberships.Count.ShouldBe(1);
        (await challenges.GetAsync(user.Id.Value, "Totp")).ShouldNotBeNull();
    }

    [Fact]
    public void ResolverGrantsPlatformRoleOnlyToConfiguredEmails()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (admin, _) = CreateUser(encryptor, "ops@test.com");
        var (other, _) = CreateUser(encryptor, "other@test.com");
        var options = Options.Create(new PlatformAdministratorsOptions
        {
            Entries =
            [
                new PlatformAdministratorEntry { Email = " OPS@test.com ", Role = "CMP Admin Full" },
                new PlatformAdministratorEntry { Email = "other@test.com", Role = "Company Administrator" }
            ]
        });

        var resolver = new ContextRoleResolver(options, encryptor, Substitute.For<IAuthorizationApi>());

        resolver.ResolvePlatformRole(admin).ShouldBe("CMP Admin Full");
        // Un rol que no es de plataforma en el directorio se ignora (fail-closed).
        resolver.ResolvePlatformRole(other).ShouldBeNull();
    }

    [Fact]
    public void EmptyDirectoryGrantsNoPlatformRole()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, _) = CreateUser(encryptor, "nobody@test.com");
        var resolver = new ContextRoleResolver(
            Options.Create(new PlatformAdministratorsOptions()), encryptor, Substitute.For<IAuthorizationApi>());

        resolver.ResolvePlatformRole(user).ShouldBeNull();
    }

    [Theory]
    [InlineData("Company Administrator", "Company Administrator")]
    [InlineData(null, "Viewer")]
    [InlineData("CMP Admin Full", "Viewer")]
    public async Task MembershipRoleNeverEscalatesToPlatformRole(string? assigned, string expected)
    {
        var authorization = Substitute.For<IAuthorizationApi>();
        authorization.GetMembershipRoleNameAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(assigned);
        var resolver = new ContextRoleResolver(
            Options.Create(new PlatformAdministratorsOptions()), new PiiEncryptor(new InMemorySecretVault()), authorization);

        (await resolver.ResolveMembershipRoleAsync(Guid.CreateVersion7(), Guid.CreateVersion7())).ShouldBe(expected);
    }

    // ================================================================
    // Inscripción TOTP con semilla pendiente.
    // ================================================================

    [Fact]
    public async Task TotpEnrollmentConfirmsAgainstTheSeedShownInTheQr()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, vault) = CreateUser(encryptor, "enroll@test.com");
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var totp = Substitute.For<ITotpService>();
        totp.GenerateSecret().Returns("FIRSTSEED", "SECONDSEED");
        totp.Verify("FIRSTSEED", "123456", Arg.Any<DateTimeOffset>()).Returns(true);

        var handler = new EnrollMfaCommandHandler(
            users, totp, encryptor, new UserKeyManager(vault), new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var first = await handler.Handle(new EnrollMfaCommand(user.Id.Value, "Totp", null, null, null), CancellationToken.None);
        first.Value.TotpSecretBase32.ShouldBe("FIRSTSEED");

        var confirm = await handler.Handle(new EnrollMfaCommand(user.Id.Value, "Totp", "123456", null, null), CancellationToken.None);

        confirm.IsSuccess.ShouldBeTrue();
        confirm.Value.Enrolled.ShouldBeTrue();
        totp.Received(1).GenerateSecret();
    }

    [Fact]
    public async Task TotpConfirmationWithoutPendingSeedIsRejected()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, vault) = CreateUser(encryptor, "late@test.com");
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new EnrollMfaCommandHandler(
            users, Substitute.For<ITotpService>(), encryptor, new UserKeyManager(vault),
            new InMemoryPendingMfaEnrollmentStore(), new FixedTimeClock(Now));

        var result = await handler.Handle(new EnrollMfaCommand(user.Id.Value, "Totp", "123456", null, null), CancellationToken.None);

        result.Error.Code.ShouldBe("totp_enrollment_expired");
    }

    [Fact]
    public async Task PendingEnrollmentStoreExpiresAndRemoves()
    {
        var store = new InMemoryPendingMfaEnrollmentStore();
        var userId = Guid.CreateVersion7();

        await store.SaveAsync(userId, "SEED", Now.AddMinutes(-1));
        (await store.GetAsync(userId, Now)).ShouldBeNull();

        await store.SaveAsync(userId, "SEED", Now.AddMinutes(5));
        (await store.GetAsync(userId, Now)).ShouldBe("SEED");
        await store.RemoveAsync(userId);
        (await store.GetAsync(userId, Now)).ShouldBeNull();
    }

    // ================================================================
    // Ligado de la sesión al titular del Bearer (claim sub).
    // ================================================================

    private static (GlobalUser User, UserSession Session, IGlobalUserRepository Users, IUserSessionRepository Sessions)
        UserWithSession(PiiEncryptor encryptor, Guid? companyId = null)
    {
        var (user, _) = CreateUser(encryptor, "owner@test.com");
        if (companyId is { } id)
        {
            user.AddMembership(id, Now);
        }

        var session = user.OpenSession(Now);
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);
        return (user, session, users, sessions);
    }

    [Fact]
    public async Task SelectContextWithForeignSessionIsUnauthorized()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var (_, session, users, sessions) = UserWithSession(encryptor, companyId);

        var handler = new SelectContextCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new SelectContextCommand(session.Id.Value, companyId, Guid.CreateVersion7()), CancellationToken.None);

        result.Error.Code.ShouldBe("session_invalid");
    }

    [Fact]
    public async Task SwitchContextWithForeignSessionIsUnauthorized()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var (_, session, users, sessions) = UserWithSession(encryptor, companyId);

        var handler = new SwitchContextCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver());

        var result = await handler.Handle(
            new SwitchContextCommand(session.Id.Value, companyId, Guid.CreateVersion7()), CancellationToken.None);

        result.Error.Code.ShouldBe("session_invalid");
    }

    [Fact]
    public async Task SelectContextForOwnSessionIssuesTokenWithMembershipRole()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var companyId = Guid.CreateVersion7();
        var (user, session, users, sessions) = UserWithSession(encryptor, companyId);
        var issued = new List<ContextualTokenRequest>();
        var companies = Substitute.For<ICompaniesApi>();
        companies.GetStatusAsync(companyId, Arg.Any<CancellationToken>()).Returns(new CompanyStatusDto(companyId, "Active"));

        var handler = new SelectContextCommandHandler(
            users, sessions, RecordingTokens(issued), companies, new FakeContextRoleResolver(null, "Operator"));

        var result = await handler.Handle(
            new SelectContextCommand(session.Id.Value, companyId, user.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        issued.ShouldHaveSingleItem().Role.ShouldBe("Operator");
    }

    [Fact]
    public async Task VerifyMfaWithForeignSessionIsUnauthorized()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (_, session, users, sessions) = UserWithSession(encryptor);

        var handler = new VerifyMfaCommandHandler(
            users, sessions, Substitute.For<IJwtTokenService>(), new InMemoryMfaChallengeStore(),
            Substitute.For<ITotpService>(), encryptor, Substitute.For<IUserKeyManager>(), new FixedTimeClock(Now),
            new FakeContextRoleResolver());

        var result = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "Totp", "123456", Guid.CreateVersion7()), CancellationToken.None);

        result.Error.Code.ShouldBe("session_invalid");
    }

    [Fact]
    public async Task VerifyTotpChallengeIssuesGlobalTokenWithResolvedRole()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, vault) = CreateUser(encryptor, "verify@test.com");
        var keyManager = new UserKeyManager(vault);
        var key = await keyManager.GetKeyAsync($"uk-{user.Id.Value:N}");
        user.EnrollMfaFactor(MfaFactorType.Totp, encryptor.Encrypt("SEED"u8.ToArray(), key), Now);
        var session = user.OpenSession(Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        var sessions = Substitute.For<IUserSessionRepository>();
        sessions.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);
        var challenges = new InMemoryMfaChallengeStore();
        await challenges.SaveAsync(new MfaChallengeState(user.Id.Value, "Totp", [], Now.AddMinutes(5), 0));
        var totp = Substitute.For<ITotpService>();
        totp.Verify("SEED", "654321", Arg.Any<DateTimeOffset>()).Returns(true);
        var issued = new List<ContextualTokenRequest>();

        var handler = new VerifyMfaCommandHandler(
            users, sessions, RecordingTokens(issued), challenges, totp, encryptor, keyManager,
            new FixedTimeClock(Now), new FakeContextRoleResolver("CMP Admin Full"));

        var result = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "Totp", "654321", user.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        var request = issued.ShouldHaveSingleItem();
        request.Role.ShouldBe("CMP Admin Full");
        request.Amr.ShouldContain("Totp");
    }

    [Fact]
    public async Task LogoutOfForeignSessionIsNotFound()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (_, session, users, sessions) = UserWithSession(encryptor);

        var handler = new LogoutCommandHandler(users, sessions, new FixedTimeClock(Now));

        var result = await handler.Handle(new LogoutCommand(session.Id.Value, Guid.CreateVersion7()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("session_not_found");
    }

    // ================================================================
    // Vista Usuarios: miembros activos con su rol.
    // ================================================================

    [Fact]
    public async Task ListCompanyMembersReturnsRoleAndDecryptedDisplayName()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var (user, vault) = CreateUser(encryptor, "list@test.com");
        var companyId = Guid.CreateVersion7();
        var membership = user.AddMembership(companyId, Now);

        var users = Substitute.For<IGlobalUserRepository>();
        users.ListActiveMembersAsync(companyId, Arg.Any<CancellationToken>()).Returns([membership]);
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new ListCompanyMembersQueryHandler(
            users, new UserKeyManager(vault), encryptor, new FakeContextRoleResolver(null, "Company Administrator"));

        var result = await handler.Handle(new ListCompanyMembersQuery(companyId), CancellationToken.None);

        var row = result.Value.ShouldHaveSingleItem();
        row.Id.ShouldBe(membership.Id.Value);
        row.Role.ShouldBe("Company Administrator");
        row.DisplayName.ShouldBe("Nombre Visible");
        row.Status.ShouldBe("Active");
    }
}
