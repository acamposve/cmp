namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Hasher de contraseñas Argon2id (Doc 04 §2.3). Parámetros OWASP exactos:
/// memoria 19 MiB (19456 KiB), iteraciones 2, paralelismo 1, salt aleatorio de
/// 16 bytes por usuario, salida codificada PHC. La implementación vive en
/// Infrastructure; el dominio y la aplicación solo conocen este contrato.
/// </summary>
public interface IPasswordHasher
{
    /// <summary>Genera el hash PHC Argon2id con salt aleatorio de 16 bytes.</summary>
    string Hash(string password);

    /// <summary>Verifica una contraseña contra el hash PHC. Nunca revela la causa del fallo.</summary>
    bool Verify(string password, string phcHash);
}

/// <summary>
/// Gestor de claves individuales por usuario (Doc 04 §2.2). Cada GlobalUser tiene
/// una clave AES-256 de 256 bits generada aleatoriamente y custodiada en el Secret
/// Manager bajo un identificador (email_key_id); la BD solo guarda la referencia.
/// </summary>
public interface IUserKeyManager
{
    /// <summary>Genera una clave individual de 256 bits para el usuario y la custodia bajo un keyId nuevo.</summary>
    Task<UserKeyLease> CreateUserKeyAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Resuelve la clave individual vigente desde el Secret Manager (solo en memoria).</summary>
    Task<byte[]> GetKeyAsync(string keyId, CancellationToken ct = default);

    /// <summary>
    /// Destruye IRREVERSIBLEMENTE la clave individual del usuario en el Secret
    /// Manager (Crypto-Shredding, Doc 04 §2.2). Operación auditada por el llamador.
    /// </summary>
    Task DestroyUserKeysAsync(Guid userId, string emailKeyId, string displayNameKeyId, CancellationToken ct = default);
}

/// <summary>Referencia a una clave individual recién creada (Doc 04 §2.2).</summary>
public sealed record UserKeyLease(string KeyId);

/// <summary>
/// Cifrador de PII (Doc 04 §2.2): AES-256-GCM con clave individual por usuario y
/// HMAC-SHA256 con pepper rotable para email_hash. El descifrado ocurre
/// exclusivamente en memoria en handlers autorizados (Doc 04 §6.2).
/// </summary>
public interface IPiiEncryptor
{
    /// <summary>Cifra el texto en claro con AES-256-GCM usando la clave individual (nonce incluido).</summary>
    byte[] Encrypt(byte[] plaintext, byte[] key);

    /// <summary>Descifra en memoria; lanza CryptographicException si la clave es incorrecta o el dato fue alterado.</summary>
    byte[] Decrypt(byte[] ciphertext, byte[] key);

    /// <summary>HMAC-SHA256 determinista del email normalizado con el pepper de sistema (32 bytes).</summary>
    byte[] ComputeEmailHash(string normalizedEmail);
}
