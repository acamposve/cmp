using System.Security.Cryptography;
using Cmp.Modules.Identity.Application;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Rutas de secretos del módulo Identity (Doc 04 §2.2).
/// </summary>
public static class SecretVaultPaths
{
    /// <summary>Pepper HMAC-SHA256 de sistema, rotable (Doc 04 §2.2).</summary>
    public const string EmailPepper = "cmp/identity/email-pepper";

    /// <summary>Clave individual del usuario (AES-256, 32 bytes).</summary>
    public static string UserKey(Guid userId) => $"cmp/identity/user-keys/{userId}";
}

/// <summary>
/// Gestor de claves individuales por usuario (Doc 04 §2.2). Genera una clave
/// AES-256 aleatoria por usuario y la custodia en el Secret Manager bajo
/// cmp/identity/user-keys/&lt;userId&gt;. La BD solo guarda la referencia (key_id).
/// </summary>
public sealed class UserKeyManager(ISecretVault vault) : IUserKeyManager
{
    public async Task<UserKeyLease> CreateUserKeyAsync(Guid userId, CancellationToken ct = default)
    {
        var keyId = $"uk-{userId:N}";
        var key = RandomNumberGenerator.GetBytes(32); // AES-256: 256 bits por usuario.
        await vault.SetSecretAsync(SecretVaultPaths.UserKey(userId), key, ct);
        return new UserKeyLease(keyId);
    }

    public async Task<byte[]> GetKeyAsync(string keyId, CancellationToken ct = default)
    {
        if (!keyId.StartsWith("uk-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(keyId[3..], "N", out var userId))
        {
            throw new CryptographicException("El identificador de clave individual no es válido.");
        }

        var key = await vault.GetSecretAsync(SecretVaultPaths.UserKey(userId), ct)
                  ?? throw new CryptographicException(
                      $"La clave individual '{keyId}' no existe: fue destruida (Crypto-Shredding) o nunca se creó.");

        return key;
    }

    public async Task DestroyUserKeysAsync(Guid userId, string emailKeyId, string displayNameKeyId, CancellationToken ct = default)
    {
        // Destrucción irreversible de la clave individual (Doc 04 §2.2). Ambas
        // referencias apuntan a la misma clave individual del usuario.
        await vault.DestroySecretAsync(SecretVaultPaths.UserKey(userId), ct);
    }
}
