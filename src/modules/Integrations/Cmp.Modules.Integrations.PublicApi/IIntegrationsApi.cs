namespace Cmp.Modules.Integrations.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Integrations (Doc 09 §6.4, Doc 01 §4.2).
/// Consumido por Identity (validación M2M), Authorization (techo de capacidades)
/// y el pipeline de la API (autenticación Modo 2/3 y enforcement de capacidades).
/// Solo lectura: la gestión de credenciales viaja por endpoints REST.
/// </summary>
public interface IIntegrationsApi
{
    /// <summary>Credencial por ClientId (metadatos; jamás material del secreto).</summary>
    Task<M2mCredentialSummaryDto?> GetByClientIdAsync(string clientId, CancellationToken ct = default);

    /// <summary>
    /// Verificación del secreto presentado (Doc 09 §3.2): HMAC-SHA256 con pepper y
    /// comparación en tiempo constante contra ambos hashes (activo + anterior en
    /// ventana de gracia). Devuelve false ante credencial inexistente/inválida.
    /// </summary>
    Task<bool> ValidateSecretAsync(string clientId, string secret, CancellationToken ct = default);

    /// <summary>La capacidad está aprobada para el producto de la credencial (techo M2M, Doc 09 §2.2).</summary>
    Task<bool> HasCapabilityAsync(string clientId, string capabilityKey, CancellationToken ct = default);

    /// <summary>Claves de capacidades aprobadas del producto (Doc 09 §2.2).</summary>
    Task<IReadOnlyList<string>> GetApprovedCapabilitiesAsync(Guid productId, CancellationToken ct = default);

    /// <summary>Contadores de integraciones para el dashboard (Doc 15 §5.2):
    /// credenciales M2M activas y productos conectados. Solo lectura.</summary>
    Task<(int ActiveCredentials, int ConnectedProducts)> CountIntegrationsAsync(CancellationToken ct = default);
}

/// <summary>Resumen de credencial M2M para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record M2mCredentialSummaryDto(
    Guid Id,
    Guid ProductId,
    string ClientId,
    string Status,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? GraceRotationEndsAt,
    IReadOnlyList<string> ApprovedCapabilities);
