namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Puerto del Secret Manager / almacén de claves desacoplado (Doc 04 §2.2).
/// Custodia el pepper HMAC de sistema y las claves individuales por usuario.
/// La BD nunca almacena claves, solo sus referencias (key_id).
/// </summary>
public interface ISecretVault
{
    /// <summary>Obtiene el secreto bajo la ruta indicada; null si no existe.</summary>
    Task<byte[]?> GetSecretAsync(string secretKey, CancellationToken ct = default);

    /// <summary>Crea o reemplaza el secreto bajo la ruta indicada.</summary>
    Task SetSecretAsync(string secretKey, byte[] value, CancellationToken ct = default);

    /// <summary>
    /// Destruye IRREVERSIBLEMENTE el secreto (Crypto-Shredding, Doc 04 §2.2).
    /// Tras esta operación el secreto no puede recuperarse por ningún medio.
    /// </summary>
    Task DestroySecretAsync(string secretKey, CancellationToken ct = default);
}

/// <summary>
/// Implementación en memoria del Secret Manager para desarrollo y pruebas de
/// integración. En producción se sustituye por el proveedor de Secret Manager
/// (Doc 15 §3) sin cambiar ningún consumidor del puerto.
/// </summary>
public sealed class InMemorySecretVault : ISecretVault
{
    private readonly Dictionary<string, byte[]> _secrets = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public Task<byte[]?> GetSecretAsync(string secretKey, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_secrets.TryGetValue(secretKey, out var value) ? value : null);
        }
    }

    public Task SetSecretAsync(string secretKey, byte[] value, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _secrets[secretKey] = value;
        }

        return Task.CompletedTask;
    }

    public Task DestroySecretAsync(string secretKey, CancellationToken ct = default)
    {
        lock (_lock)
        {
            // Destrucción irreversible: se elimina y se sobrescribe el buffer.
            if (_secrets.Remove(secretKey, out var value))
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(value);
            }
        }

        return Task.CompletedTask;
    }
}
