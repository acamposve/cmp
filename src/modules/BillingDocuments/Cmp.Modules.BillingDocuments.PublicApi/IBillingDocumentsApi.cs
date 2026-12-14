namespace Cmp.Modules.BillingDocuments.PublicApi;

/// <summary>
/// Contrato público en memoria del módulo BillingDocuments (Doc 08 §7.1, Doc 01 §4.2).
/// Consumido por Licenses (activación por pago) y el host. Solo lectura.
/// </summary>
public interface IBillingDocumentsApi
{
    /// <summary>Indica si la suscripción tiene cobertura activa sustentada por al
    /// menos una factura Paid vigente (Doc 08 §4.1). Alimenta la activación de
    /// licencias del módulo Licenses (Doc 07 §3.2 paso 4).</summary>
    Task<bool> HasActiveCoverageAsync(Guid companyId, Guid subscriptionId, CancellationToken ct = default);
}

/// <summary>Resumen de factura para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record InvoiceSummaryDto(
    Guid Id,
    Guid CompanyId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    DateTimeOffset? PaidAt,
    string Status);
