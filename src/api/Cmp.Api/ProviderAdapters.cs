using Cmp.Modules.Authorization.Application;
using Cmp.Modules.Authorization.Domain;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Infrastructure;
using Cmp.Modules.Licenses.Application;
using Cmp.Modules.Products.PublicApi;
using Cmp.Modules.Subscriptions.PublicApi;

namespace Cmp.Api;

/// <summary>
/// Adaptador del puerto ILeaseSigningKeyProvider: resuelve la clave privada ES256
/// activa desde el Secret Manager de Identity (misma familia de claves que los
/// tokens, Doc 04 §4.2), de modo que el kid del lease es verificable en el mismo JWKS.
/// </summary>
public sealed class SecretVaultLeaseSigningKeyProvider(
    Cmp.Modules.Identity.Infrastructure.ISecretVault vault) : ILeaseSigningKeyProvider
{
    public async Task<(string KeyId, byte[] PrivateKeyPkcs8)> GetActiveSigningKeyAsync(CancellationToken ct = default)
    {
        var kidRaw = await vault.GetSecretAsync("cmp/identity/jwt-signing/active-kid", ct)
            ?? throw new System.Security.Cryptography.CryptographicException("No hay clave de firma activa.");
        var kid = System.Text.Encoding.UTF8.GetString(kidRaw);
        var pkcs8 = await vault.GetSecretAsync($"cmp/identity/jwt-signing/{kid}", ct)
            ?? throw new System.Security.Cryptography.CryptographicException($"La clave de firma '{kid}' no existe.");
        return (kid, pkcs8);
    }
}

/// <summary>
/// Adaptador real del puerto IUserQuotaProvider de Identity (W1-T4) respaldado por
/// el catálogo de suscripciones (constitution §7.2, Doc 04 §5.1). Reemplaza al
/// adaptador ilimitado inicial de W1.
/// </summary>
public sealed class SubscriptionUserQuotaProvider(ISubscriptionsApi subscriptions) : IUserQuotaProvider
{
    public async Task<int> GetUserQuotaLimitAsync(Guid companyId, CancellationToken ct = default) =>
        await subscriptions.GetUserQuotaLimitAsync(companyId, ct);
}

/// <summary>
/// Adaptador real del techo del plan (Doc 05 §2.2 invariante 3): interseca las
/// capacidades contratadas por la empresa (Subscriptions) con las capacidades
/// APROBADAS del producto en el catálogo (Doc 06 §4.3.1). Una capacidad
/// PendingApproval/Rejected jamás entra al techo.
/// </summary>
public sealed class ContractedCapabilitiesProvider(
    ISubscriptionsApi subscriptions,
    IProductsApi products) : IContractedCapabilitiesProvider
{
    public async Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
        Guid companyId, Guid productId, CancellationToken ct = default)
    {
        var contracted = await subscriptions.GetContractedCapabilitiesAsync(companyId, ct);
        var approved = await products.GetApprovedCapabilitiesAsync(productId, ct);

        // Intersección: contratado ∩ aprobado (Doc 05 §2.2 invariante 3 + Doc 06 §4.3.1).
        var ceiling = new HashSet<PermissionKey>();
        foreach (var key in contracted)
        {
            if (approved.Contains(key) && PermissionKey.Create(key) is { } permissionKey)
            {
                ceiling.Add(permissionKey);
            }
        }

        return ceiling;
    }
}
