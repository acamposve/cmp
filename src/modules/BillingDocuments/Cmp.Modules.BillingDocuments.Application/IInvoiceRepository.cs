using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Application;

/// <summary>Repositorio del agregado Invoice (Doc 01 §4.3). RLS por company_id.</summary>
public interface IInvoiceRepository
{
    Task<Invoice?> GetByIdAsync(InvoiceId id, CancellationToken ct = default);

    /// <summary>Factura vigente con la referencia externa dada (I-7: unicidad por
    /// empresa de referencias externas no anuladas).</summary>
    Task<Invoice?> GetByExternalRefAsync(Guid companyId, string externalDocumentRef, CancellationToken ct = default);

    Task<IReadOnlyList<Invoice>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default);

    Task<IReadOnlyList<Invoice>> ListAllAsync(CancellationToken ct = default);

    /// <summary>Ítems de cobertura de facturas Paid (no anuladas) de las suscripciones
    /// indicadas: único universo que sustenta cobertura activa (Doc 08 §4.1).</summary>
    Task<IReadOnlyList<InvoiceItem>> ListPaidItemsBySubscriptionsAsync(
        IReadOnlyCollection<Guid> subscriptionIds, CancellationToken ct = default);

    /// <summary>Ítems de las facturas indicadas (para el detector de huecos).</summary>
    Task<IReadOnlyList<InvoiceItem>> ListItemsByInvoiceIdsAsync(
        IReadOnlyCollection<Guid> invoiceIds, CancellationToken ct = default);

    /// <summary>Reemplazo existente de la factura original (1:1, Doc 02 §3.5).</summary>
    Task<InvoiceReplacement?> GetReplacementByOriginalAsync(InvoiceId originalInvoiceId, CancellationToken ct = default);

    Task AddAsync(Invoice invoice, CancellationToken ct = default);

    Task AddReplacementAsync(InvoiceReplacement replacement, CancellationToken ct = default);
}
