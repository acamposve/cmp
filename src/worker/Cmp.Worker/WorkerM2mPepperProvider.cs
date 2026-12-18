using Cmp.Modules.Integrations.Infrastructure;

namespace Cmp.Worker;

/// <summary>
/// Adaptador del pepper HMAC M2M (Doc 09 §3.2) para el Worker: resuelve el mismo
/// pepper del Secret Manager de Identity que la API, de modo que los hashes
/// persistidos verifican en ambos procesos. Genera (256 bits CSPRNG) si no existe.
/// La ruta del secreto se duplica deliberadamente: el Worker no referencia el host
/// de composición Cmp.Api (Doc 01 §4.1).
/// </summary>
public sealed class WorkerM2mPepperProvider(
    Cmp.Modules.Identity.Infrastructure.ISecretVault vault) : IM2mPepperProvider
{
    /// <summary>Ruta del pepper en el Secret Manager (misma que Cmp.Api).</summary>
    public const string SecretKey = "cmp/integrations/m2m-pepper";

    public async Task<byte[]> GetPepperAsync(CancellationToken ct = default)
    {
        var existing = await vault.GetSecretAsync(SecretKey, ct);
        if (existing is { Length: 32 })
        {
            return existing;
        }

        var pepper = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        await vault.SetSecretAsync(SecretKey, pepper, ct);
        return pepper;
    }
}
