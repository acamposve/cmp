using Cmp.Modules.Identity.Infrastructure;
using Cmp.Modules.Licenses.Application;

namespace Cmp.Worker;

/// <summary>
/// Adaptador del puerto <see cref="ILeaseSigningKeyProvider"/> en el Worker. El
/// Worker no emite leases, pero resuelve el módulo Licenses para las evaluaciones
/// de mora; este adaptador evita acoplar el host a Cmp.Api y resuelve la clave
/// activa desde el mismo Secret Manager de Identity cuando se invoque.
/// </summary>
public sealed class WorkerLeaseSigningKeyProvider(ISecretVault vault) : ILeaseSigningKeyProvider
{
    public async Task<(string KeyId, byte[] PrivateKeyPkcs8)> GetActiveSigningKeyAsync(
        CancellationToken ct = default)
    {
        var kidRaw = await vault.GetSecretAsync("cmp/identity/jwt-signing/active-kid", ct)
            ?? throw new System.Security.Cryptography.CryptographicException("No hay clave de firma activa.");
        var kid = System.Text.Encoding.UTF8.GetString(kidRaw);
        var pkcs8 = await vault.GetSecretAsync($"cmp/identity/jwt-signing/{kid}", ct)
            ?? throw new System.Security.Cryptography.CryptographicException($"La clave de firma '{kid}' no existe.");
        return (kid, pkcs8);
    }
}
