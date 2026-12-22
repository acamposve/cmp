namespace Cmp.Modules.Licenses.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo Licenses (Doc 07 §6.1, Doc 01 §4.2).
/// Consumido por Integrations (lease M2M), Authorization y el host. Solo lectura
/// salvo la emisión de leases firmados.
/// </summary>
public interface ILicensesApi
{
    /// <summary>Licencia activa de la empresa para el producto (constitution §8.2).</summary>
    Task<LicenseSummaryDto?> GetByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default);

    /// <summary>Todas las licencias (cualquier estado) de la empresa para el producto.
    /// Usado por Sync Digest para alcance y estado autoritativo (Doc 09 §5).</summary>
    Task<IReadOnlyList<LicenseSummaryDto>> ListByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default);

    /// <summary>
    /// Emite un Signed License Lease ES256 de 72 h (constitution §11.7, Doc 07 §5).
    /// Invariante de seguridad (Doc 07 §4.3): rechaza si la Company, la Subscription
    /// o la License no están Active.
    /// </summary>
    Task<SignedLicenseLeaseDto> IssueSignedLeaseAsync(
        Guid companyId, Guid productId, CancellationToken ct = default);

    /// <summary>Suspende las licencias Active de la empresa (constitution §10.2).</summary>
    Task<bool> SuspendByCompanyAsync(Guid companyId, string reason, CancellationToken ct = default);

    /// <summary>Reactiva las licencias suspendidas de la empresa (constitution §10.3).</summary>
    Task<bool> ReactivateByCompanyAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Indica si la empresa tiene al menos una licencia Active
    /// (actividad comercial vigente, Doc 08 §5.1). Solo lectura.</summary>
    Task<bool> HasActiveCommercialActivityAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Contador global de licencias activas para el dashboard (Doc 15 §5.2).
    /// Solo lectura, contadores enteros.</summary>
    Task<int> CountActiveAsync(CancellationToken ct = default);
}

/// <summary>Resumen de licencia para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record LicenseSummaryDto(
    Guid Id,
    Guid CompanyId,
    Guid SubscriptionId,
    Guid ProductId,
    string Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset? SuspendedAt,
    DateTimeOffset? RevokedAt);

/// <summary>Signed License Lease emitido (JWS compacto ES256, Doc 07 §5.1).</summary>
public sealed record SignedLicenseLeaseDto(
    string LeaseToken,
    string KeyId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);
