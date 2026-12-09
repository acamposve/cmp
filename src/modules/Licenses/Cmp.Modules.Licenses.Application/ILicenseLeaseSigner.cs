namespace Cmp.Modules.Licenses.Application;

using Cmp.Modules.Licenses.PublicApi;

/// <summary>
/// Puerto de firma criptográfica del Signed License Lease (constitution §11.7,
/// Doc 07 §5.1): JWS compacto ES256 (ECDSA P-256) con kid verificable en el JWKS
/// (misma familia de claves que los tokens, Doc 04 §4.2). La implementación vive
/// en Infrastructure (Es256LicenseLeaseSigner).
/// </summary>
public interface ILicenseLeaseSigner
{
    /// <summary>
    /// Firma el lease con los claims exactos del Doc 07 §4.2 y TTL máximo de 72 h.
    /// </summary>
    Task<SignedLicenseLeaseDto> SignAsync(SignedLeaseRequest request, CancellationToken ct = default);
}

/// <summary>Claims del lease (Doc 07 §4.2). TTL máximo 72 h desde la emisión.</summary>
public sealed record SignedLeaseRequest(
    Guid LicenseId,
    Guid CompanyId,
    Guid ProductId,
    Guid SubscriptionId,
    int UserQuotaLimit,
    IReadOnlyList<string> EnabledModules,
    IReadOnlyList<string> ApprovedCapabilities,
    DateTimeOffset IssuedAtUtc)
{
    /// <summary>TTL máximo del lease: 72 horas (constitution §11.7, Doc 07 §4.2).</summary>
    public static readonly TimeSpan MaxTtl = TimeSpan.FromHours(72);
}

/// <summary>
/// Puerto de acceso a la clave privada de firma de leases (misma familia ES256 que
/// los tokens, Doc 04 §4.2). La implementación vive en el composition root (Cmp.Api)
/// y resuelve la clave desde el Secret Manager de Identity.
/// </summary>
public interface ILeaseSigningKeyProvider
{
    /// <summary>Devuelve (kid, clave privada PKCS#8) de la clave activa de firma.</summary>
    Task<(string KeyId, byte[] PrivateKeyPkcs8)> GetActiveSigningKeyAsync(CancellationToken ct = default);
}
