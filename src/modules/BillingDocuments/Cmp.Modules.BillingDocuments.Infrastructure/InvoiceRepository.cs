using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>Repositorio EF Core del agregado Invoice (Doc 08 §2.1). RLS por company_id.</summary>
public sealed class InvoiceRepository(BillingDocumentsDbContext dbContext) : IInvoiceRepository
{
    public async Task<Invoice?> GetByIdAsync(InvoiceId id, CancellationToken ct = default)
        => await dbContext.Invoices
            .Include(i => i.Items)
            .FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<Invoice?> GetByExternalRefAsync(
        Guid companyId, string externalDocumentRef, CancellationToken ct = default)
        => await dbContext.Invoices.FirstOrDefaultAsync(i =>
            i.CompanyId == companyId && i.ExternalDocumentRef == externalDocumentRef, ct);

    public async Task<IReadOnlyList<Invoice>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => await dbContext.Invoices
            .Include(i => i.Items)
            .Where(i => i.CompanyId == companyId)
            .OrderBy(i => i.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Invoice>> ListAllAsync(CancellationToken ct = default)
        => await dbContext.Invoices
            .Include(i => i.Items)
            .OrderBy(i => i.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<InvoiceItem>> ListPaidItemsBySubscriptionsAsync(
        IReadOnlyCollection<Guid> subscriptionIds, CancellationToken ct = default)
    {
        if (subscriptionIds.Count == 0)
        {
            return [];
        }

        // Solo facturas Paid (no anuladas) sustentan cobertura (Doc 08 §4.1).
        var items = await dbContext.InvoiceItems
            .Where(item => subscriptionIds.Contains(item.SubscriptionId)
                && dbContext.Invoices.Any(inv =>
                    inv.Id == item.InvoiceId && inv.Status == InvoiceStatus.Paid))
            .ToListAsync(ct);
        return items;
    }

    public async Task<IReadOnlyList<InvoiceItem>> ListItemsByInvoiceIdsAsync(
        IReadOnlyCollection<Guid> invoiceIds, CancellationToken ct = default)
    {
        if (invoiceIds.Count == 0)
        {
            return [];
        }

        var items = await dbContext.InvoiceItems
            .Where(item => invoiceIds.Contains(item.InvoiceId.Value))
            .ToListAsync(ct);
        return items;
    }

    public async Task<InvoiceReplacement?> GetReplacementByOriginalAsync(
        InvoiceId originalInvoiceId, CancellationToken ct = default)
        => await dbContext.InvoiceReplacements
            .FirstOrDefaultAsync(r => r.OriginalInvoiceId == originalInvoiceId, ct);

    public async Task AddAsync(Invoice invoice, CancellationToken ct = default)
        => await dbContext.Invoices.AddAsync(invoice, ct);

    public async Task AddReplacementAsync(InvoiceReplacement replacement, CancellationToken ct = default)
        => await dbContext.InvoiceReplacements.AddAsync(replacement, ct);
}
