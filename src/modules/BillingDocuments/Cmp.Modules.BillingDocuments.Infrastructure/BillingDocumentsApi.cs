using Cmp.BuildingBlocks.Application;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Cmp.Modules.BillingDocuments.PublicApi;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>Implementación del contrato público en memoria (Doc 08 §7.1).</summary>
public sealed class BillingDocumentsApi(IInvoiceRepository repository) : IBillingDocumentsApi
{
    public async Task<bool> HasActiveCoverageAsync(
        Guid companyId, Guid subscriptionId, CancellationToken ct = default)
    {
        var items = await repository.ListPaidItemsBySubscriptionsAsync([subscriptionId], ct);
        var now = DateTimeOffset.UtcNow;
        return items.Any(i =>
            i.CompanyId == companyId
            && i.CoverageStartAt <= now
            && now < i.CoverageEndAt);
    }
}
