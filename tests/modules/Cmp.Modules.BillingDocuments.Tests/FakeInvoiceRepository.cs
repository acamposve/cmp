using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;

namespace Cmp.Modules.BillingDocuments.Tests;

/// <summary>Repositorio en memoria para pruebas unitarias (Doc 01 §4.3).</summary>
public sealed class FakeInvoiceRepository : IInvoiceRepository
{
    public List<Invoice> Invoices { get; } = [];
    public List<InvoiceReplacement> Replacements { get; } = [];

    public Task<Invoice?> GetByIdAsync(InvoiceId id, CancellationToken ct = default)
        => Task.FromResult(Invoices.FirstOrDefault(i => i.Id == id));

    public Task<Invoice?> GetByExternalRefAsync(Guid companyId, string externalDocumentRef, CancellationToken ct = default)
        => Task.FromResult(Invoices.FirstOrDefault(i =>
            i.CompanyId == companyId && i.ExternalDocumentRef == externalDocumentRef));

    public Task<IReadOnlyList<Invoice>> ListByCompanyAsync(Guid companyId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Invoice>>(Invoices.Where(i => i.CompanyId == companyId).ToList());

    public Task<IReadOnlyList<Invoice>> ListAllAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Invoice>>(Invoices.ToList());

    public Task<IReadOnlyList<InvoiceItem>> ListPaidItemsBySubscriptionsAsync(
        IReadOnlyCollection<Guid> subscriptionIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<InvoiceItem>>(Invoices
            .Where(i => i.Status == InvoiceStatus.Paid)
            .SelectMany(i => i.Items)
            .Where(i => subscriptionIds.Contains(i.SubscriptionId))
            .ToList());

    public Task<IReadOnlyList<InvoiceItem>> ListItemsByInvoiceIdsAsync(
        IReadOnlyCollection<Guid> invoiceIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<InvoiceItem>>(Invoices
            .Where(i => invoiceIds.Contains(i.Id.Value))
            .SelectMany(i => i.Items)
            .ToList());

    public Task<InvoiceReplacement?> GetReplacementByOriginalAsync(InvoiceId originalInvoiceId, CancellationToken ct = default)
        => Task.FromResult(Replacements.FirstOrDefault(r => r.OriginalInvoiceId == originalInvoiceId));

    public Task AddAsync(Invoice invoice, CancellationToken ct = default)
    {
        Invoices.Add(invoice);
        return Task.CompletedTask;
    }

    public Task AddReplacementAsync(InvoiceReplacement replacement, CancellationToken ct = default)
    {
        Replacements.Add(replacement);
        return Task.CompletedTask;
    }
}
