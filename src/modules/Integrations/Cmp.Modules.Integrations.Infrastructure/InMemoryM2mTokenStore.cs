using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Cmp.Modules.Integrations.Application;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>
/// Caché de hashes del token M2M opaco (Doc 09 §4.2): el token en claro solo
/// existe en la respuesta de POST /api/v1/integrations/token; la caché guarda
/// únicamente su SHA-256 con expiración (mismo patrón que los refresh tokens,
/// Doc 04 §2.3). En producción se sustituye por el store distribuido sin cambiar
/// consumidores.
/// </summary>
public sealed class InMemoryM2mTokenStore(IOptions<IntegrationsOptions> options) : IM2mTokenStore
{
    private readonly ConcurrentDictionary<string, M2mTokenEntry> _tokens = new(StringComparer.Ordinal);
    private readonly int _lifetimeMinutes = Math.Max(1, options.Value.M2mTokenLifetimeMinutes);

    public Task<(string Token, DateTimeOffset ExpiresAtUtc)> IssueAsync(
        Guid credentialId, Guid productId, string clientId,
        IReadOnlyList<string> approvedCapabilities, CancellationToken ct = default)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(_lifetimeMinutes);

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        _tokens[hash] = new M2mTokenEntry(credentialId, productId, clientId, expiresAt, approvedCapabilities);

        return Task.FromResult((token, expiresAt));
    }

    public Task<M2mTokenPrincipal?> ResolveAsync(string token, CancellationToken ct = default)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        if (!_tokens.TryGetValue(hash, out var entry))
        {
            return Task.FromResult<M2mTokenPrincipal?>(null);
        }

        if (entry.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            _tokens.TryRemove(hash, out _);
            return Task.FromResult<M2mTokenPrincipal?>(null);
        }

        return Task.FromResult<M2mTokenPrincipal?>(new M2mTokenPrincipal(
            entry.CredentialId, entry.ProductId, entry.ClientId, entry.ApprovedCapabilities));
    }

    private sealed record M2mTokenEntry(
        Guid CredentialId, Guid ProductId, string ClientId, DateTimeOffset ExpiresAtUtc,
        IReadOnlyList<string> ApprovedCapabilities);
}
