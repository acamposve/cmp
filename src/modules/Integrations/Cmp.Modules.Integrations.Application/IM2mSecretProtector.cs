namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Puerto de protección de secretos M2M (Doc 09 §3.2): HMAC-SHA256 con pepper del
/// Secret Manager. La implementación vive en el host (adaptador sobre ISecretVault
/// de Identity); la aplicación solo conoce el puerto. El pepper jamás vive en la
/// base de datos ni en configuración plana (constitution §25.1).
/// </summary>
public interface IM2mSecretHasher
{
    /// <summary>Calcula HMAC-SHA256(pepper, secret) del secreto presentado (Base64Url).</summary>
    byte[] Hash(string secret);

    /// <summary>Genera un secreto CSPRNG de 256 bits codificado en Base64Url (Doc 09 §3.1).</summary>
    string GenerateSecret();
}

/// <summary>
/// Puerto de emisión/validación del token M2M opaco de corta duración (Doc 09 §4.2):
/// el token se valida contra una caché de hashes (mismo patrón que los refresh
/// tokens, Doc 04 §2.3). La infraestructura lo implementa; la aplicación solo
/// conoce el puerto.
/// </summary>
public interface IM2mTokenStore
{
    /// <summary>Emite un token opaco asociado a la credencial y devuelve su expiración.</summary>
    Task<(string Token, DateTimeOffset ExpiresAtUtc)> IssueAsync(
        Guid credentialId, Guid productId, string clientId,
        IReadOnlyList<string> approvedCapabilities, CancellationToken ct = default);

    /// <summary>Resuelve la credencial asociada al token opaco; null si es inválido o expiró.</summary>
    Task<M2mTokenPrincipal?> ResolveAsync(string token, CancellationToken ct = default);
}

/// <summary>Identidad M2M resuelta desde un token opaco o desde Basic (Doc 09 §4).</summary>
public sealed record M2mTokenPrincipal(
    Guid CredentialId,
    Guid ProductId,
    string ClientId,
    IReadOnlyList<string> ApprovedCapabilities);
