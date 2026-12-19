using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Authorization.PublicApi;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Integrations.Domain;
using Cmp.Modules.Licenses.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Servicio del Sync Digest de estado (Doc 09 §5): valida el alcance del producto,
/// compone el estado autoritativo de la empresa, mantiene los epochs monótonos y
/// devuelve el digest SHA-256 canónico. Solo lectura lógica; únicamente persiste
/// la fotografía técnica de epochs cuando detecta un cambio de estado.
/// </summary>
public sealed class SyncDigestService(
    ICompaniesApi companies,
    ILicensesApi licensesApi,
    ISubscriptionsApi subscriptions,
    IAuthorizationApi authorization,
    ISyncDigestStateRepository states,
    IUnitOfWork unitOfWork,
    ITenantContextAccessor tenantAccessor,
    TimeProvider clock)
{
    /// <summary>
    /// Devuelve el digest de la empresa para el producto, o null si la empresa no
    /// está en el alcance del producto (sin licencias del producto o inexistente).
    /// </summary>
    public async Task<SyncDigestResponse?> GetAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || productId == Guid.Empty)
        {
            return null;
        }

        return await RunAsPlatformAsync(async () =>
        {
            var now = clock.GetUtcNow();

            var company = await companies.GetStatusAsync(companyId, ct);
            if (string.Equals(company.Status, "NotFound", StringComparison.Ordinal))
            {
                return null;
            }

            // Alcance anti-enumeración (Doc 09 §5.2): solo empresas con licencias
            // de este producto. Se incluyen las suspendidas para que el producto
            // pueda detectar drift tras una suspensión por mora.
            var productLicenses = await licensesApi.ListByCompanyAndProductAsync(companyId, productId, ct);
            if (productLicenses.Count == 0)
            {
                return null;
            }

            var activeSubscription = await subscriptions.GetActiveByCompanyAndProductAsync(companyId, productId, ct);
            var userQuotaLimit = await subscriptions.GetUserQuotaLimitAsync(companyId, ct);
            var permissionsFingerprint = await authorization.GetEffectivePermissionsFingerprintAsync(
                companyId, productId, now, ct);

            var activeLicenses = productLicenses
                .Where(l => string.Equals(l.Status, "Active", StringComparison.Ordinal))
                .OrderBy(l => l.Id)
                .Select(l => new SyncDigestLicense(
                    l.Id,
                    l.ProductId,
                    activeSubscription?.CurrentPeriodEnd.ToUnixTimeSeconds()))
                .ToList();

            IReadOnlyList<SyncDigestSubscription> activeSubscriptions = activeSubscription is null
                ? []
                :
                [
                    new SyncDigestSubscription(
                        activeSubscription.Id,
                        activeSubscription.ProductId,
                        activeSubscription.Status,
                        activeSubscription.CurrentPeriodEnd.ToUnixTimeSeconds(),
                        activeSubscription.UserQuotaLimit,
                        activeSubscription.ContractedModuleIds.OrderBy(m => m).ToList()),
                ];

            var snapshot = new SyncDigestSnapshot(
                company.Status,
                activeLicenses,
                activeSubscriptions,
                EffectivePermissionsEpoch: 0,
                userQuotaLimit,
                SyncDigestCalculator.CurrentSchemaVersion);
            var stateFingerprint = SyncDigestCalculator.ComputeStateFingerprint(snapshot, permissionsFingerprint);

            var existing = await states.GetByCompanyAndProductAsync(companyId, productId, ct);
            var permissionsChanged = existing is not null
                && !string.Equals(existing.PermissionsFingerprint, permissionsFingerprint, StringComparison.Ordinal);
            var stateChanged = existing is not null
                && !string.Equals(existing.StateFingerprint, stateFingerprint, StringComparison.Ordinal);

            var stateEpoch = existing is null ? 1 : existing.StateEpoch + (stateChanged ? 1 : 0);
            var permissionsEpoch = existing is null ? 1 : existing.PermissionsEpoch + (permissionsChanged ? 1 : 0);

            var finalSnapshot = snapshot with { EffectivePermissionsEpoch = permissionsEpoch };
            var digest = SyncDigestCalculator.ComputeDigest(finalSnapshot);

            if (existing is null)
            {
                await states.AddAsync(SyncDigestState.Create(
                    companyId, productId, stateEpoch, permissionsEpoch,
                    stateFingerprint, permissionsFingerprint, digest, now), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            else if (stateChanged || permissionsChanged)
            {
                existing.Advance(
                    stateEpoch, permissionsEpoch, stateFingerprint, permissionsFingerprint, digest, now);
                await unitOfWork.SaveChangesAsync(ct);
            }

            return new SyncDigestResponse(
                companyId, productId, digest, stateEpoch, now, SyncDigestCalculator.CurrentSchemaVersion);
        });
    }

    private async Task<T> RunAsPlatformAsync<T>(Func<Task<T>> body)
    {
        var previous = tenantAccessor.Current;
        tenantAccessor.SetContext(new TenantContext(
            null, null, null, IsPlatformAdmin: true, Guid.CreateVersion7()));
        try
        {
            return await body();
        }
        finally
        {
            tenantAccessor.SetContext(previous);
        }
    }
}
