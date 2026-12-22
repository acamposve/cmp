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

    /// <summary>Estado comercial calculado (Doc 08 §5.1). Consumido por el endpoint
    /// de solo lectura y otros módulos; nunca muta datos.</summary>
    Task<CommercialStatusDto> GetCommercialStatusAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Número de facturas vencidas e impagas (umbral de mora, Doc 08 §5.2).</summary>
    Task<int> CountOverdueUnpaidInvoicesAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Factura con sus ítems de cobertura (consulta interna entre módulos).</summary>
    Task<InvoiceDetailsDto?> GetInvoiceAsync(Guid invoiceId, CancellationToken ct = default);

    /// <summary>Contadores globales de facturas para el dashboard (Doc 15 §5.2):
    /// registradas (no anuladas), pendientes y vencidas. SOLO contadores enteros:
    /// jamás importes (constitution §2.2, Doc 15 §5.2 regla 1).</summary>
    Task<(int Registered, int Pending, int Overdue)> GetGlobalInvoiceCountersAsync(CancellationToken ct = default);
}

/// <summary>Estado comercial calculado de una empresa (inmutable, Doc 08 §7.1).</summary>
public sealed record CommercialStatusDto(
    Guid CompanyId,
    string Status,
    int OverdueUnpaidInvoices,
    int PendingNotDueInvoices);

/// <summary>Resumen de factura para otros módulos (inmutable, Doc 01 §4.5).</summary>
public sealed record InvoiceSummaryDto(
    Guid Id,
    Guid CompanyId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    DateTimeOffset? PaidAt,
    string Status);

/// <summary>Factura con sus ítems de cobertura para consumo interno (W3-T5).</summary>
public sealed record InvoiceDetailsDto(
    Guid Id,
    Guid CompanyId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    DateTimeOffset? PaidAt,
    string Status,
    IReadOnlyList<InvoiceItemDetailsDto> Items);

/// <summary>Ítem de cobertura de una factura (inmutable, Doc 01 §4.5).</summary>
public sealed record InvoiceItemDetailsDto(
    Guid Id,
    Guid SubscriptionId,
    Guid ModuleId,
    DateTimeOffset CoverageStartAt,
    DateTimeOffset CoverageEndAt);
