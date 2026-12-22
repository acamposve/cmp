using Cmp.BuildingBlocks.Application;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Cmp.Modules.BillingDocuments.PublicApi;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>Implementación del contrato público en memoria (Doc 08 §7.1).</summary>
public sealed class BillingDocumentsApi(
    IInvoiceRepository repository,
    ISubscriptionsApi subscriptions,
    ILicensesApi licenses,
    IOptions<CommercialStatusOptions> options,
    TimeProvider clock) : IBillingDocumentsApi
{
    public async Task<bool> HasActiveCoverageAsync(
        Guid companyId, Guid subscriptionId, CancellationToken ct = default)
    {
        var items = await repository.ListPaidItemsBySubscriptionsAsync([subscriptionId], ct);
        var now = clock.GetUtcNow();
        return items.Any(i =>
            i.CompanyId == companyId
            && i.CoverageStartAt <= now
            && now < i.CoverageEndAt);
    }

    public async Task<CommercialStatusDto> GetCommercialStatusAsync(
        Guid companyId, CancellationToken ct = default)
    {
        var result = await EvaluateAsync(companyId, clock.GetUtcNow(), ct);
        return new CommercialStatusDto(
            companyId,
            result.Status.ToString(),
            result.OverdueUnpaidInvoices,
            result.PendingNotDueInvoices);
    }

    public async Task<int> CountOverdueUnpaidInvoicesAsync(
        Guid companyId, CancellationToken ct = default)
    {
        var result = await EvaluateAsync(companyId, clock.GetUtcNow(), ct);
        return result.OverdueUnpaidInvoices;
    }

    public async Task<InvoiceDetailsDto?> GetInvoiceAsync(
        Guid invoiceId, CancellationToken ct = default)
    {
        if (invoiceId == Guid.Empty)
        {
            return null;
        }

        var invoice = await repository.GetByIdAsync(InvoiceId.From(invoiceId), ct);
        if (invoice is null)
        {
            return null;
        }

        return new InvoiceDetailsDto(
            invoice.Id.Value,
            invoice.CompanyId,
            invoice.ExternalDocumentRef,
            invoice.IssuedAt,
            invoice.DueAt,
            invoice.PaidAt,
            invoice.Status.ToString(),
            invoice.Items.Select(item => new InvoiceItemDetailsDto(
                item.Id.Value,
                item.SubscriptionId,
                item.ModuleId,
                item.CoverageStartAt,
                item.CoverageEndAt)).ToList());
    }

    public async Task<(int Registered, int Pending, int Overdue)> GetGlobalInvoiceCountersAsync(
        CancellationToken ct = default)
    {
        // Contadores enteros, jamás importes (Doc 15 §5.2 regla 1, constitution §2.2).
        var invoices = await repository.ListAllAsync(ct);
        var now = clock.GetUtcNow();
        var active = invoices.Where(i => i.Status != InvoiceStatus.Anulada).ToList();
        var registered = active.Count;
        var pending = active.Count(i => i.Status == InvoiceStatus.Pending && i.DueAt > now);
        var overdue = active.Count(i => i.Status == InvoiceStatus.Pending && i.DueAt <= now);
        return (registered, pending, overdue);
    }

    private async Task<CommercialStatusResult> EvaluateAsync(
        Guid companyId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var companyInvoices = await repository.ListByCompanyAsync(companyId, ct);
        var hasActiveActivity = await subscriptions.HasActiveCommercialActivityAsync(companyId, ct)
            || await licenses.HasActiveCommercialActivityAsync(companyId, ct);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.CommercialTimeZoneId);
        return CommercialStatusEngine.Evaluate(hasActiveActivity, companyInvoices, nowUtc, timeZone);
    }
}
