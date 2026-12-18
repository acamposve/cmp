using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Integrations.Application;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Integrations.Tests;

/// <summary>
/// Pruebas del servicio de tokens M2M (Doc 09 §4.2): emisión con Basic válido,
/// rechazo de credenciales inválidas/expiradas/revocadas y resolución de tokens
/// opacos. Complementan la cobertura de Application (≥ 80 %).
/// </summary>
public sealed class M2mTokenServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task IssueTokenWithValidCredentialsReturnsToken()
    {
        var repository = new FakeM2mCredentialRepository();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-1", new FixedPepperSecretHasher().Hash("secreto-valido"),
            [], null, Now);
        await repository.AddAsync(credential);
        var store = new InMemoryTokenStoreForTests();
        var service = new M2mTokenService(
            repository, new FixedPepperSecretHasher(), store,
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        var result = await service.IssueTokenAsync("cmp-client-1", "secreto-valido");

        result.ShouldNotBeNull();
        result.Value.Token.ShouldNotBeNullOrWhiteSpace();
        result.Value.ExpiresAtUtc.ShouldBeGreaterThan(Now);
    }

    [Fact]
    public async Task IssueTokenWithWrongSecretReturnsNull()
    {
        var repository = new FakeM2mCredentialRepository();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-2", new FixedPepperSecretHasher().Hash("secreto-valido"),
            [], null, Now);
        await repository.AddAsync(credential);
        var service = new M2mTokenService(
            repository, new FixedPepperSecretHasher(), new InMemoryTokenStoreForTests(),
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        (await service.IssueTokenAsync("cmp-client-2", "secreto-incorrecto")).ShouldBeNull();
    }

    [Fact]
    public async Task IssueTokenWithUnknownClientIdReturnsNull()
    {
        var service = new M2mTokenService(
            new FakeM2mCredentialRepository(), new FixedPepperSecretHasher(), new InMemoryTokenStoreForTests(),
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        (await service.IssueTokenAsync("cmp-desconocido", "secreto")).ShouldBeNull();
    }

    [Fact]
    public async Task IssueTokenWithRevokedCredentialReturnsNull()
    {
        var repository = new FakeM2mCredentialRepository();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-3", new FixedPepperSecretHasher().Hash("s"),
            [], null, Now);
        credential.Revoke("baja", Now);
        await repository.AddAsync(credential);
        var service = new M2mTokenService(
            repository, new FixedPepperSecretHasher(), new InMemoryTokenStoreForTests(),
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        (await service.IssueTokenAsync("cmp-client-3", "s")).ShouldBeNull();
    }

    [Fact]
    public async Task IssueTokenWithEmptyInputsReturnsNull()
    {
        var service = new M2mTokenService(
            new FakeM2mCredentialRepository(), new FixedPepperSecretHasher(), new InMemoryTokenStoreForTests(),
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        (await service.IssueTokenAsync("", "s")).ShouldBeNull();
        (await service.IssueTokenAsync("c", "")).ShouldBeNull();
    }

    [Fact]
    public async Task ResolveTokenReturnsPrincipalForIssuedToken()
    {
        var repository = new FakeM2mCredentialRepository();
        var credential = M2mCredential.Create(
            Guid.CreateVersion7(), "cmp-client-3", new FixedPepperSecretHasher().Hash("s"),
            ["cap-1"], null, Now);
        await repository.AddAsync(credential);
        var store = new InMemoryTokenStoreForTests();
        var service = new M2mTokenService(
            repository, new FixedPepperSecretHasher(), store,
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        var issued = await service.IssueTokenAsync("cmp-client-3", "s");
        issued.ShouldNotBeNull();
        var principal = await service.ResolveTokenAsync(issued.Value.Token);

        principal.ShouldNotBeNull();
        principal.ClientId.ShouldBe("cmp-client-3");
        principal.ApprovedCapabilities.ShouldContain("cap-1");
    }

    [Fact]
    public async Task ResolveUnknownTokenReturnsNull()
    {
        var service = new M2mTokenService(
            new FakeM2mCredentialRepository(), new FixedPepperSecretHasher(), new InMemoryTokenStoreForTests(),
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        (await service.ResolveTokenAsync("token-desconocido")).ShouldBeNull();
    }

    [Fact]
    public async Task ResolveEmptyTokenReturnsNull()
    {
        var service = new M2mTokenService(
            new FakeM2mCredentialRepository(), new FixedPepperSecretHasher(), new InMemoryTokenStoreForTests(),
            Options.Create(new IntegrationsOptions()), new FixedTimeProvider(Now),
            NullLogger<M2mTokenService>.Instance);

        (await service.ResolveTokenAsync("")).ShouldBeNull();
    }

    /// <summary>Store en memoria mínimo para pruebas unitarias.</summary>
    private sealed class InMemoryTokenStoreForTests : IM2mTokenStore
    {
        private readonly Dictionary<string, (M2mTokenPrincipal Principal, DateTimeOffset ExpiresAt)> _tokens = [];

        public Task<(string Token, DateTimeOffset ExpiresAtUtc)> IssueAsync(
            Guid credentialId, Guid productId, string clientId,
            IReadOnlyList<string> approvedCapabilities, CancellationToken cancellationToken = default)
        {
            var token = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            var expiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(token)));
            _tokens[hash] = (new M2mTokenPrincipal(credentialId, productId, clientId, approvedCapabilities), expiresAt);
            return Task.FromResult((token, expiresAt));
        }

        public Task<M2mTokenPrincipal?> ResolveAsync(string token, CancellationToken cancellationToken = default)
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(token)));
            return Task.FromResult(
                _tokens.TryGetValue(hash, out var entry) && entry.ExpiresAt > DateTimeOffset.UtcNow
                    ? entry.Principal
                    : null);
        }
    }
}
