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
/// Pruebas de handlers de autenticación (Doc 04 §6.2): login con rechazo neutro
/// y bloqueo temporal, refresh con detección de robo, recuperación de contraseña
/// con respuesta neutra, y selección de contexto con validación de empresa.
/// </summary>
public class IdentityAuthHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static IPasswordHasher CreateHasher()
    {
        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Hash(Arg.Any<string>()).Returns(c => "$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA");
        hasher.Verify(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        return hasher;
    }

    private static GlobalUser CreateActiveUser(PiiEncryptor encryptor, string email = "user@example.com")
    {
        var emailHash = encryptor.ComputeEmailHash(email);
        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);
        var key = keyManager.CreateUserKeyAsync(Guid.CreateVersion7()).GetAwaiter().GetResult();
        var userKey = keyManager.GetKeyAsync(key.KeyId).GetAwaiter().GetResult();
        var emailCiphertext = encryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(email), userKey);
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA")!;
        return GlobalUser.Register(UserId.New(), emailHash, emailCiphertext, key.KeyId, null, key.KeyId, passwordHash, Now);
    }

    [Fact]
    public async Task U5LoginWithInvalidCredentialsReturnsNeutralError()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns((GlobalUser?)null);

        var handler = new LoginCommandHandler(
            users, Substitute.For<IUserSessionRepository>(), Substitute.For<IRefreshTokenRepository>(),
            Substitute.For<IPasswordHasher>(), encryptor, Substitute.For<ILoginThrottle>(),
            Substitute.For<IMfaPolicy>(), Substitute.For<IJwtTokenService>(), Substitute.For<IEmailCodeGenerator>(),
            Substitute.For<IMfaChallengeStore>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver(), new FixedTimeClock(Now));

        var result = await handler.Handle(new LoginCommand("user@test.com", "wrong", null), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("invalid_credentials");
    }

    [Fact]
    public async Task U6LoginWithDeactivatedAccountReturnsSameNeutralError()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var users = Substitute.For<IGlobalUserRepository>();
        var user = CreateActiveUser(encryptor);
        user.Deactivate("test", Now);
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(user);

        var handler = new LoginCommandHandler(
            users, Substitute.For<IUserSessionRepository>(), Substitute.For<IRefreshTokenRepository>(),
            Substitute.For<IPasswordHasher>(), encryptor, Substitute.For<ILoginThrottle>(), Substitute.For<IMfaPolicy>(),
            Substitute.For<IJwtTokenService>(), Substitute.For<IEmailCodeGenerator>(),
            Substitute.For<IMfaChallengeStore>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver(), new FixedTimeClock(Now));

        var result = await handler.Handle(new LoginCommand("user@test.com", "any", null), CancellationToken.None);

        // Rechazo neutro: mismo error que credenciales inválidas (Doc 04 §5.2).
        result.Error.Code.ShouldBe("invalid_credentials");
    }

    [Fact]
    public async Task U6LoginLocksOutAfterFiveConsecutiveFailures()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns((GlobalUser?)null);
        var throttle = new InMemoryLoginThrottle();
        var emailHash = encryptor.ComputeEmailHash("user@test.com");

        var handler = new LoginCommandHandler(
            users, Substitute.For<IUserSessionRepository>(), Substitute.For<IRefreshTokenRepository>(),
            Substitute.For<IPasswordHasher>(), encryptor, throttle, Substitute.For<IMfaPolicy>(),
            Substitute.For<IJwtTokenService>(), Substitute.For<IEmailCodeGenerator>(),
            Substitute.For<IMfaChallengeStore>(), Substitute.For<ICompaniesApi>(), new FakeContextRoleResolver(), new FixedTimeClock(Now));

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await handler.Handle(new LoginCommand("user@test.com", "wrong", null), CancellationToken.None);
        }

        // 423: bloqueo temporal tras 5 intentos fallidos (Doc 04 §6.1).
        throttle.IsLockedOut(emailHash, Now).ShouldBeTrue();
    }

    [Fact]
    public async Task U9RefreshWithRotatedTokenRevokesSessionAndEmitsSessionRevoked()
    {
        var users = Substitute.For<IGlobalUserRepository>();
        var refreshTokens = Substitute.For<IRefreshTokenRepository>();
        var outbox = Substitute.For<IOutboxWriter>();
        var clock = new FixedTimeClock(Now);
        var userId = UserId.New();
        var sessionId = SessionId.New();

        var rotatedToken = new RefreshToken(SessionId.New(), sessionId, userId, SHA256.HashData([1, 2, 3]), Now.AddDays(7));
        rotatedToken.MarkRotated(Now);
        refreshTokens.GetByTokenHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(rotatedToken);

        var handler = new RefreshTokenCommandHandler(
            users, Substitute.For<IUserSessionRepository>(), refreshTokens,
            Substitute.For<IJwtTokenService>(), outbox, Substitute.For<Cmp.BuildingBlocks.Application.IUnitOfWork>(), clock, new FakeContextRoleResolver());

        var result = await handler.Handle(new RefreshTokenCommand("any-opaque-token"), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("refresh_reuse_detected");

        // Toda la sesión revocada + SessionRevoked en Outbox (Doc 04 §3.3).
        await users.Received(1).GetByIdAsync(userId, Arg.Any<CancellationToken>());
        await outbox.Received(1).EnqueueAsync(
            Arg.Is<Cmp.BuildingBlocks.EventContracts.IntegrationEventEnvelope>(e =>
                e.EventType == "SessionRevoked" && e.Priority == EventPriority.HighPriorityRevocation),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task U10PasswordRecoveryReturnsNeutralSuccessForUnknownEmail()
    {
        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns((GlobalUser?)null);
        var recoveryTokens = Substitute.For<IPasswordRecoveryTokenRepository>();

        var handler = new PasswordRecoveryCommandHandler(
            users, recoveryTokens, new PiiEncryptor(new InMemorySecretVault()), new FixedTimeClock(Now));

        var result = await handler.Handle(new PasswordRecoveryCommand("ghost@test.com"), CancellationToken.None);

        // Respuesta neutra 202: éxito aunque el email no exista (Doc 04 §5.2).
        result.IsSuccess.ShouldBeTrue();
        await recoveryTokens.DidNotReceive().AddAsync(Arg.Any<PasswordRecoveryToken>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task U11ResetPasswordRevokesAllSessions()
    {
        var encryptor = new PiiEncryptor(new InMemorySecretVault());
        var vault = new InMemorySecretVault();
        var keyManager = new UserKeyManager(vault);
        var user = CreateActiveUser(encryptor, keyManager);

        var users = Substitute.For<IGlobalUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var opaque = "recovery-token-opaque";
        var tokenHash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));
        var recoveryTokens = Substitute.For<IPasswordRecoveryTokenRepository>();
        recoveryTokens.GetByTokenHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(new PasswordRecoveryToken(PasswordRecoveryTokenId.New(), user.Id, tokenHash, Now.AddMinutes(10)));

        var hasher = Substitute.For<IPasswordHasher>();
        hasher.Hash(Arg.Any<string>()).Returns("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA");

        var session = user.OpenSession(Now);
        user.Sessions.Count.ShouldBe(1);

        var handler = new ResetPasswordCommandHandler(users, recoveryTokens, hasher, new FixedTimeClock(Now));
        var result = await handler.Handle(new ResetPasswordCommand(opaque, "NewPassword123!"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.Sessions.ShouldAllBe(s => !s.IsActive);
    }

    private static GlobalUser CreateActiveUser(PiiEncryptor encryptor, UserKeyManager keyManager)
    {
        var email = "reset@test.com";
        var emailHash = encryptor.ComputeEmailHash(email);
        var key = keyManager.CreateUserKeyAsync(UserId.New().Value).GetAwaiter().GetResult();
        var emailCiphertext = encryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(email), keyManager.GetKeyAsync(key.KeyId).GetAwaiter().GetResult());
        var passwordHash = PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAA")!;
        return GlobalUser.Register(UserId.New(), emailHash, emailCiphertext, key.KeyId, null, key.KeyId, passwordHash, Now);
    }
}
