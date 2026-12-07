using System.Security.Cryptography;
using Cmp.Modules.Identity.Application;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Cifrador de PII (Doc 04 §2.2): AES-256-GCM con la clave individual del
/// usuario (nonce de 12 bytes aleatorio por operación + tag de autenticación de
/// 16 bytes) y HMAC-SHA256 con pepper de sistema para email_hash. El pepper es
/// rotable: se custodia en el Secret Manager y su rotación se audita (Doc 14).
/// </summary>
public sealed class PiiEncryptor(ISecretVault vault) : IPiiEncryptor
{
    private const int NonceSize = 12;   // GCM estándar: 96 bits.
    private const int TagSize = 16;     // Tag de autenticación GCM: 128 bits.

    public byte[] Encrypt(byte[] plaintext, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(key);

        if (key.Length != 32)
        {
            throw new CryptographicException("La clave individual debe ser de 256 bits (32 bytes).");
        }

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        // Formato: [nonce (12) | ciphertext | tag (16)].
        var result = new byte[NonceSize + ciphertext.Length + TagSize];
        Buffer.BlockCopy(nonce, 0, result, 0, NonceSize);
        Buffer.BlockCopy(ciphertext, 0, result, NonceSize, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, result, NonceSize + ciphertext.Length, TagSize);

        CryptographicOperations.ZeroMemory(nonce);
        return result;
    }

    public byte[] Decrypt(byte[] ciphertext, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        if (ciphertext.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("El texto cifrado no tiene la longitud mínima esperada.");
        }

        var nonce = ciphertext[..NonceSize];
        var tag = ciphertext[^TagSize..];
        var data = ciphertext[NonceSize..^TagSize];
        var plaintext = new byte[data.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, data, tag, plaintext);

        return plaintext;
    }

    public async Task<byte[]> ComputeEmailHashAsync(string normalizedEmail, CancellationToken ct = default)
    {
        var pepper = await ResolvePepperAsync(ct);
        return ComputeEmailHashWithPepper(normalizedEmail, pepper);
    }

    public byte[] ComputeEmailHash(string normalizedEmail)
    {
        // Resolución síncrona del pepper (bootstrap incluido) para el contrato
        // síncrono de IPiiEncryptor; en flujos async usar ComputeEmailHashAsync.
        var pepper = ResolvePepperAsync(CancellationToken.None).GetAwaiter().GetResult();
        return ComputeEmailHashWithPepper(normalizedEmail, pepper);
    }

    private static byte[] ComputeEmailHashWithPepper(string normalizedEmail, byte[] pepper)
    {
        if (pepper.Length != 32)
        {
            throw new CryptographicException("El pepper HMAC debe ser una clave de sistema de 32 bytes.");
        }

        using var hmac = new HMACSHA256(pepper);
        return hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(normalizedEmail));
    }

    private async Task<byte[]> ResolvePepperAsync(CancellationToken ct)
    {
        var pepper = await vault.GetSecretAsync(SecretVaultPaths.EmailPepper, ct);
        if (pepper is null)
        {
            // Bootstrap: genera el pepper de 32 bytes la primera vez (rotable, Doc 04 §2.2).
            pepper = RandomNumberGenerator.GetBytes(32);
            await vault.SetSecretAsync(SecretVaultPaths.EmailPepper, pepper, ct);
        }

        return pepper;
    }
}
