using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Infrastructure;

namespace Cmp.Modules.Identity.Tests;

/// <summary>
/// Harness criptográfico real (Argon2id + AES-256-GCM + HMAC pepper) sobre el
/// InMemorySecretVault, compartido por las pruebas unitarias U1-U12.
/// </summary>
public static class IdentityCryptoTestHarness
{
    public static (IPasswordHasher Hasher, IPiiEncryptor Encryptor, IUserKeyManager KeyManager, InMemorySecretVault Vault) Create()
    {
        var vault = new InMemorySecretVault();
        var encryptor = new PiiEncryptor(vault);
        return (new Argon2idPasswordHasher(), encryptor, new UserKeyManager(vault), vault);
    }
}
