using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Emisión y validación del token M2M opaco de corta duración (Doc 09 §4.2):
/// intercambio ClientId/ClientSecret por token de 10 min que evita transmitir el
/// secreto en cada request. El token se valida contra una caché de hashes (mismo
/// patrón que los refresh tokens, Doc 04 §2.3). Los intentos fallidos se registran
/// para detección de fuerza bruta (Doc 09 §6.5).
/// </summary>
public sealed partial class M2mTokenService(
    IM2mCredentialRepository credentials,
    IM2mSecretHasher hasher,
    IM2mTokenStore tokenStore,
    IOptions<IntegrationsOptions> options,
    TimeProvider clock,
    ILogger<M2mTokenService> logger)
{
    private readonly int _tokenLifetimeMinutes = Math.Max(1, options.Value.M2mTokenLifetimeMinutes);

    /// <summary>
    /// Intercambia ClientId/ClientSecret por un token M2M opaco (Doc 09 §4.2).
    /// Devuelve null ante credencial inválida, expirada o revocada (401, sin
    /// revelar si el ClientId existe).
    /// </summary>
    public async Task<(string Token, DateTimeOffset ExpiresAtUtc)?> IssueTokenAsync(
        string clientId, string secret, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret))
        {
            return null;
        }

        var credential = await credentials.GetByClientIdAsync(clientId, ct);
        if (credential is null)
        {
            // Tiempo constante aproximado incluso con ClientId inexistente (anti-enumeración).
            _ = hasher.Hash(secret);
            LogFailedTokenAttempt(clientId);
            return null;
        }

        var presentedHash = hasher.Hash(secret);
        if (!credential.MatchesSecret(presentedHash, clock.GetUtcNow()))
        {
            LogFailedTokenAttempt(clientId);
            return null;
        }

        return await tokenStore.IssueAsync(
            credential.Id.Value, credential.ProductId, credential.ClientId, credential.ApprovedCapabilities, ct);
    }

    /// <summary>Resuelve el principal M2M desde un token opaco (Modo 2/3, Doc 09 §4).</summary>
    public async Task<M2mTokenPrincipal?> ResolveTokenAsync(string token, CancellationToken ct = default) =>
        string.IsNullOrEmpty(token) ? null : await tokenStore.ResolveAsync(token, ct);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Failed M2M token issuance attempt (ClientId {ClientId}); recorded for brute-force detection.")]
    private partial void LogFailedTokenAttempt(string clientId);
}
