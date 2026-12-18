using Cmp.Modules.Integrations.Infrastructure;

namespace Cmp.Api;

/// <summary>
/// Adaptador del pepper HMAC M2M (Doc 09 §3.2) sobre el Secret Manager de
/// Identity (ISecretVault): el pepper vive bajo la ruta cmp/integrations/m2m-pepper
/// y se genera (256 bits CSPRNG) si no existe. Jamás en la base de datos ni en
/// configuración plana (constitution §25.1).
/// </summary>
public sealed class SecretVaultM2mPepperProvider(
    Cmp.Modules.Identity.Infrastructure.ISecretVault vault) : IM2mPepperProvider
{
    public const string SecretKey = "cmp/integrations/m2m-pepper";

    public async Task<byte[]> GetPepperAsync(CancellationToken ct = default)
    {
        var existing = await vault.GetSecretAsync(SecretKey, ct);
        if (existing is { Length: 32 })
        {
            return existing;
        }

        // Generación CSPRNG de 256 bits en el primer arranque (constitution §25.1).
        var pepper = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        await vault.SetSecretAsync(SecretKey, pepper, ct);
        return pepper;
    }
}
