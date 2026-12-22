using Cmp.Modules.Administration.Application;
using Cmp.Modules.Administration.PublicApi;
using Cmp.Modules.BillingDocuments.PublicApi;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Events.PublicApi;
using Cmp.Modules.Identity.PublicApi;
using Cmp.Modules.Integrations.PublicApi;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Modules.PublicApi;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Api;

/// <summary>
/// Adaptador del puerto IDashboardCounterSource (Doc 15 §5.2 regla 2): agrega los
/// contadores del dashboard consultando los CONTRATOS PÚBLICOS de los demás
/// módulos (Doc 01 §4.2); jamás consulta tablas ajenas (Doc 01 §4.5). Todos los
/// valores son contadores enteros: cero importes (constitution §2.2).
/// </summary>
public sealed class PublicApiDashboardCounterSource(
    ICompaniesApi companies,
    IBillingDocumentsApi billing,
    ISubscriptionsApi subscriptions,
    ILicensesApi licenses,
    IModulesApi modules,
    IProductsApi products,
    IIdentityApi identity,
    IIntegrationsApi integrations,
    IEventsApi events) : IDashboardCounterSource
{
    public async Task<(int Active, int Suspended)> CountCompaniesAsync(CancellationToken ct = default)
    {
        var all = await companies.ListActiveOrSuspendedAsync(ct);
        return (all.Count(c => c.Status == "Active"), all.Count(c => c.Status == "Suspended"));
    }

    public Task<(int Registered, int Pending, int Overdue)> CountInvoicesAsync(CancellationToken ct = default)
        => billing.GetGlobalInvoiceCountersAsync(ct);

    public Task<int> CountActiveSubscriptionsAsync(CancellationToken ct = default)
        => subscriptions.CountActiveAsync(ct);

    public Task<int> CountActiveLicensesAsync(CancellationToken ct = default)
        => licenses.CountActiveAsync(ct);

    public async Task<int> CountActiveModulesAsync(CancellationToken ct = default)
    {
        // Módulos activos del catálogo (Doc 15 §5.2): para cada producto activo,
        // los módulos con Status Active.
        var activeProducts = await products.ListActiveProductsAsync(ct);
        var total = 0;
        foreach (var product in activeProducts)
        {
            var productModules = await modules.ListModulesByProductAsync(product.Id, ct);
            total += productModules.Count(m => m.Status == "Active");
        }

        return total;
    }

    public Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default)
        => identity.CountUsersAsync(ct);

    public async Task<int> CountCompaniesOverUserQuotaAsync(CancellationToken ct = default)
    {
        // Empresas sobre cupo (Doc 03 §5.2): miembros activos > cupo contratado.
        var all = await companies.ListActiveOrSuspendedAsync(ct);
        var overQuota = 0;
        foreach (var company in all)
        {
            var activeMembers = await identity.CountActiveMembersAsync(company.Id, ct);
            var quotaLimit = await subscriptions.GetUserQuotaLimitAsync(company.Id, ct);
            if (activeMembers > quotaLimit)
            {
                overQuota++;
            }
        }

        return overQuota;
    }

    public Task<(int ActiveCredentials, int ConnectedProducts)> CountIntegrationsAsync(CancellationToken ct = default)
        => integrations.CountIntegrationsAsync(ct);

    public async Task<Cmp.Modules.Administration.PublicApi.EventDistributionSummaryDto> GetEventDistributionAsync(
        CancellationToken ct = default)
    {
        var distribution = await events.GetEventDistributionAsync(ct);
        return new Cmp.Modules.Administration.PublicApi.EventDistributionSummaryDto(
            distribution.DeliveredLast24h,
            distribution.Pending,
            distribution.DeadLetter,
            distribution.AverageDeliverySeconds);
    }
}
