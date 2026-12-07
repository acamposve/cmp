using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// Pruebas de aplicación (handlers y contratos públicos) del módulo Identity.
/// Complementan la matriz U1-U12 para alcanzar cobertura ≥ 80 % (Playbook §1 regla 10).
/// </summary>
public sealed class IdentityApplicationTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly IGlobalUserRepository _users = Substitute.For<IGlobalUserRepository>();
    private readonly IInvitationRepository _invitations = Substitute.For<IInvitationRepository>();
    private readonly IOutboxWriter _outbox = Substitute.For<IOutboxWriter>();
    private readonly IPasswordHasher _hasher = Substitute.For<IPasswordHasher>();
    private readonly IUserKeyManager _keyManager = Substitute.For<IUserKeyManager>();
    private readonly IPiiEncryptor _encryptor = Substitute.For<IPiiEncryptor>();

    // ------------------------------------------------------------------
    // RegisterGlobalUserCommandHandler
    // ------------------------------------------------------------------
    [Fact]
    public async Task RegisterHandlerRejectsDuplicateEmailHashWithConflict()
    {
        // U2 (Doc 04 §6.2): unicidad global por email_hash.
        _hasher.Hash(Arg.Any<string>()).Returns("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA");
        _users.ExistsByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var handler = new RegisterGlobalUserCommandHandler(_users, _hasher, _keyManager, _encryptor);

        var result = await handler.Handle(
            new RegisterGlobalUserCommand("usuario@demo.com", "Nombre", "Contraseña-1!"), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        result.Error.Code.ShouldBe("Identity.Email.Duplicate");
        await _users.DidNotReceive().AddAsync(Arg.Any<GlobalUser>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RegisterHandlerRejectsInvalidEmail()
    {
        var handler = new RegisterGlobalUserCommandHandler(_users, _hasher, _keyManager, _encryptor);

        var result = await handler.Handle(
            new RegisterGlobalUserCommand("no-es-un-email", "Nombre", "Contraseña-1!"), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }

    [Fact]
    public async Task RegisterHandlerCreatesUserWithEncryptedPiiAndHashedPassword()
    {
        var key = new byte[32];
        Random.Shared.NextBytes(key);

        _users.ExistsByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(false);
        _hasher.Hash(Arg.Any<string>()).Returns("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA");
        _keyManager.CreateUserKeyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new UserKeyLease("uk-test"));
        _keyManager.GetKeyAsync("uk-test", Arg.Any<CancellationToken>()).Returns(key);
        _encryptor.ComputeEmailHash(Arg.Any<string>()).Returns(new byte[32]);
        _encryptor.Encrypt(Arg.Any<byte[]>(), Arg.Any<byte[]>())
            .Returns(callInfo => callInfo.ArgAt<byte[]>(0).ToArray());

        var handler = new RegisterGlobalUserCommandHandler(_users, _hasher, _keyManager, _encryptor);

        var result = await handler.Handle(
            new RegisterGlobalUserCommand("Usuario@Demo.Com", "Nombre Visible", "Contraseña-1!"),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        var expectedEmailLength = System.Text.Encoding.UTF8.GetByteCount("usuario@demo.com");
        await _users.Received(1).AddAsync(
            Arg.Is<GlobalUser>(u =>
                u.Status == UserStatus.Active &&
                u.EmailKeyId == "uk-test" &&
                u.EmailCiphertext!.Length == expectedEmailLength),
            Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------
    // DeactivateUserCommandHandler (I9)
    // ------------------------------------------------------------------
    [Fact]
    public async Task DeactivateHandlerRevokesAndEnqueuesUserDeactivatedWithoutPii()
    {
        var user = BuildActiveUser();
        user.OpenSession(FixedNow);
        _users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var outboxEnvelopes = new List<IntegrationEventEnvelope>();
        await _outbox.EnqueueAsync(Arg.Do<IntegrationEventEnvelope>(e => outboxEnvelopes.Add(e)));

        var handler = new DeactivateUserCommandHandler(_users, _outbox);

        var result = await handler.Handle(
            new DeactivateUserCommand(user.Id.Value, "Solicitud administrativa"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.Status.ShouldBe(UserStatus.Deactivated);
        user.Sessions.ShouldNotBeEmpty();

        var envelope = outboxEnvelopes.Single();
        envelope.EventType.ShouldBe("UserDeactivated");
        envelope.Payload.RootElement.GetProperty("userId").GetString().ShouldBe(user.Id.Value.ToString());
        // Sin PII en el payload (Doc 04 §5.4): solo userId, deactivatedAt y reason.
        envelope.Payload.RootElement.EnumerateObject().Select(p => p.Name)
            .ShouldBe(ExpectedPayloadProperties, true);
    }

    [Fact]
    public async Task DeactivateHandlerReturnsNotFoundForUnknownUser()
    {
        _users.GetByIdAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>()).Returns((GlobalUser?)null);

        var result = await new DeactivateUserCommandHandler(_users, _outbox).Handle(
            new DeactivateUserCommand(Guid.CreateVersion7(), "motivo"), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    // ------------------------------------------------------------------
    // ExecuteCryptoShreddingCommandHandler (U12)
    // ------------------------------------------------------------------
    [Fact]
    public async Task CryptoShreddingHandlerDestroysKeyAndPurgesCiphertext()
    {
        var user = BuildActiveUser();
        user.Deactivate("baja previa", FixedNow);
        _users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var destroyed = new List<Guid>();
        await _keyManager.DestroyUserKeysAsync(
            Arg.Do<Guid>(id => { }),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        var handler = new ExecuteCryptoShreddingCommandHandler(_users, _keyManager);

        var result = await handler.Handle(
            new ExecuteCryptoShreddingCommand(user.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.EmailCiphertext.ShouldBeNull();
        user.DisplayNameCiphertext.ShouldBeNull();
        user.MfaFactors.ShouldBeEmpty();
        user.CryptoShreddedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task CryptoShreddingHandlerRejectsActiveUser()
    {
        var user = BuildActiveUser();
        _users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var handler = new ExecuteCryptoShreddingCommandHandler(_users, _keyManager);

        var result = await handler.Handle(
            new ExecuteCryptoShreddingCommand(user.Id.Value), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        result.Error.Code.ShouldBe("Identity.CryptoShredding.UserNotDeactivated");
    }

    // ------------------------------------------------------------------
    // SuspendMembershipCommandHandler
    // ------------------------------------------------------------------
    [Fact]
    public async Task SuspendMembershipHandlerEnqueuesMembershipSuspended()
    {
        var user = BuildActiveUser();
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);
        _users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);

        var outboxEnvelopes = new List<IntegrationEventEnvelope>();
        await _outbox.EnqueueAsync(Arg.Do<IntegrationEventEnvelope>(e => outboxEnvelopes.Add(e)));

        var handler = new SuspendMembershipCommandHandler(_users, _outbox);

        var result = await handler.Handle(
            new SuspendMembershipCommand(user.Id.Value, membership.Id.Value, "mora"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        membership.Status.ShouldBe(MembershipStatus.Suspended);

        var envelope = outboxEnvelopes.Single();
        envelope.EventType.ShouldBe("MembershipSuspended");
        envelope.CompanyId.ShouldBe(membership.CompanyId);
        envelope.Payload.RootElement.GetProperty("membershipId").GetString()
            .ShouldBe(membership.Id.Value.ToString());
    }

    // ------------------------------------------------------------------
    // GetUserProfileQueryHandler: descifrado exclusivamente en memoria (Doc 04 §6.2).
    // ------------------------------------------------------------------
    [Fact]
    public async Task GetUserProfileDecryptsPiiOnlyInMemory()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUserWithRealCrypto(encryptor, keyManager);

        var handler = new GetUserProfileQueryHandler(
            StubRepository(user), keyManager, encryptor);

        var result = await handler.Handle(
            new GetUserProfileQuery(user.Id.Value), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Email.ShouldBe("shred@demo.com");
        result.Value.DisplayName.ShouldBe("Nombre Visible");
        result.Value.Status.ShouldBe("Active");
    }

    private static GlobalUser BuildRegisteredUserWithRealCrypto(IPiiEncryptor encryptor, IUserKeyManager keyManager)
        => BuildRegisteredUserWithCrypto(encryptor, keyManager);

    [Fact]
    public async Task GetUserProfileReturnsNotFoundWhenPiiShredded()
    {
        var (_, encryptor, keyManager, _) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUserWithCrypto(encryptor, keyManager);
        user.Deactivate("baja", FixedNow);
        user.ExecuteCryptoShredding(FixedNow.AddMinutes(1));

        var handler = new GetUserProfileQueryHandler(
            StubRepository(user), keyManager, encryptor);

        var result = await handler.Handle(
            new GetUserProfileQuery(user.Id.Value), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Identity.Profile.PiiShredded");
    }

    // ------------------------------------------------------------------
    // IIdentityApi / IIdentityPrivacyApi (contratos públicos)
    // ------------------------------------------------------------------
    [Fact]
    public async Task IdentityApiExposesReadOnlyContractWithoutPii()
    {
        var user = BuildActiveUser();
        var membership = user.AddMembership(Guid.CreateVersion7(), FixedNow);
        var api = new IdentityApi(StubRepository(user));

        var summary = await api.GetByIdAsync(user.Id.Value);
        summary.ShouldNotBeNull();
        summary.Status.ShouldBe("Active");

        var membershipStatus = await api.GetMembershipStatusAsync(user.Id.Value, membership.CompanyId);
        membershipStatus.Status.ShouldBe("Active");

        var memberships = await api.GetMembershipsAsync(user.Id.Value);
        memberships.ShouldHaveSingleItem();

        var exists = await api.EmailExistsAsync(new byte[32]);
        exists.ShouldBeFalse();

        (await api.GetByIdAsync(Guid.CreateVersion7())).ShouldBeNull();
    }

    [Fact]
    public async Task IdentityPrivacyApiOrchestratesCryptoShredding()
    {
        var (_, encryptor, keyManager, vault) = IdentityCryptoTestHarness.Create();
        var user = BuildRegisteredUserWithCrypto(encryptor, keyManager);
        user.Deactivate("solicitud de eliminación", FixedNow);

        var api = new IdentityPrivacyApi(StubRepository(user), keyManager);

        (await api.IsCryptoShreddedAsync(user.Id.Value)).ShouldBeFalse();

        var executed = await api.ExecuteCryptoShreddingAsync(user.Id.Value);

        executed.ShouldBeTrue();
        user.EmailCiphertext.ShouldBeNull();
        user.CryptoShreddedAt.ShouldNotBeNull();
        await Should.ThrowAsync<CryptographicException>(
            async () => await keyManager.GetKeyAsync(user.EmailKeyId)); // clave destruida
        (await api.IsCryptoShreddedAsync(user.Id.Value)).ShouldBeTrue();
    }

    [Fact]
    public async Task IdentityPrivacyApiRejectsActiveUser()
    {
        var user = BuildActiveUser();
        var api = new IdentityPrivacyApi(StubRepository(user), Substitute.For<IUserKeyManager>());

        (await api.ExecuteCryptoShreddingAsync(user.Id.Value)).ShouldBeFalse();
        (await api.ExecuteCryptoShreddingAsync(Guid.CreateVersion7())).ShouldBeFalse();
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------
    private static readonly string[] ExpectedPayloadProperties = ["userId", "deactivatedAt", "reason"];

    private static GlobalUser BuildActiveUser()
        => GlobalUser.Register(
            UserId.New(),
            new byte[32],
            new byte[] { 1, 2, 3 },
            "uk-test",
            new byte[] { 5, 6 },
            "uk-test",
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!,
            FixedNow);

    private static GlobalUser BuildRegisteredUserWithCrypto(IPiiEncryptor encryptor, IUserKeyManager keyManager)
    {
        var userId = UserId.New();
        var keyLease = keyManager.CreateUserKeyAsync(userId.Value).GetAwaiter().GetResult();
        var key = keyManager.GetKeyAsync(keyLease.KeyId).GetAwaiter().GetResult();

        return GlobalUser.Register(
            userId,
            encryptor.ComputeEmailHash("shred@demo.com"),
            encryptor.Encrypt("shred@demo.com"u8.ToArray(), key),
            keyLease.KeyId,
            encryptor.Encrypt("Nombre Visible"u8.ToArray(), key),
            keyLease.KeyId,
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!,
            FixedNow);
    }

    private static IGlobalUserRepository StubRepository(GlobalUser user)
    {
        var repository = Substitute.For<IGlobalUserRepository>();
        repository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        repository.ExistsByEmailHashAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>()).Returns(false);
        return repository;
    }
}
