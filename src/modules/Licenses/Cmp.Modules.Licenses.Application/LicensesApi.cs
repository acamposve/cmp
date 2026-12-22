using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Licenses.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Modules.Licenses.Application;

/// <summary>Implementación del contrato público ILicensesApi (Doc 07 §6.1).</summary>
public sealed class LicensesApi(
    ILicenseRepository licenses,
    ISubscriptionsApi subscriptionsApi,
    IProductsApi productsApi,
    ILicenseLeaseSigner signer,
    IAuditRecorder audit,
    IClock clock) : ILicensesApi
{
    public async Task<LicenseSummaryDto?> GetByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        var license = await licenses.GetActiveByCompanyAndProductAsync(companyId, productId, ct);
        return license is null ? null : license.MapToSummary();
    }

    public async Task<IReadOnlyList<LicenseSummaryDto>> ListByCompanyAndProductAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        var all = await licenses.ListByCompanyAsync(companyId, ct);
        return all
            .Where(l => l.ProductId == productId)
            .OrderBy(l => l.Id.Value)
            .Select(l => l.MapToSummary())
            .ToList();
    }

    public async Task<SignedLicenseLeaseDto> IssueSignedLeaseAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        var handler = new IssueSignedLeaseCommandHandler(
            licenses, subscriptionsApi, productsApi, signer, audit, clock);
        var result = await handler.Handle(new IssueSignedLeaseCommand(companyId, productId), ct);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value!;
    }

    public async Task<bool> SuspendByCompanyAsync(Guid companyId, string reason, CancellationToken ct = default)
    {
        var all = await licenses.ListByCompanyAsync(companyId, ct);
        var targets = all.Where(l => l.Status == LicenseStatus.Active).ToList();
        foreach (var license in targets)
        {
            license.Suspend(reason, DateTimeOffset.UtcNow);
        }

        return targets.Count > 0;
    }

    public async Task<bool> ReactivateByCompanyAsync(Guid companyId, CancellationToken ct = default)
    {
        var suspended = await licenses.ListSuspendedByCompanyAsync(companyId, ct);
        foreach (var license in suspended)
        {
            license.Reactivate(DateTimeOffset.UtcNow);
        }

        return suspended.Count > 0;
    }

    public async Task<bool> HasActiveCommercialActivityAsync(Guid companyId, CancellationToken ct = default)
        => await licenses.HasActiveByCompanyAsync(companyId, ct);

    public async Task<int> CountActiveAsync(CancellationToken ct = default)
    {
        // Contador global para el dashboard (Doc 15 §5.2): solo lectura.
        var all = await licenses.ListAllAsync(ct);
        return all.Count(l => l.Status == LicenseStatus.Active);
    }
}
