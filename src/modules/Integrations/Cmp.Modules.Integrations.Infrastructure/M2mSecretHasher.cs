using System.Security.Cryptography;
using System.Text;
using Cmp.Modules.Integrations.Application;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>
/// Puerto del proveedor del pepper HMAC (Doc 09 §3.2): el pepper vive en el
/// Secret Manager (constitution §25.1), jamás en la base de datos ni en
/// configuración plana. El host lo implementa sobre ISecretVault de Identity.
/// </summary>
public interface IM2mPepperProvider
{
    /// <summary>Pepper de 256 bits para HMAC-SHA256 de secretos M2M (Doc 09 §3.2).</summary>
    Task<byte[]> GetPepperAsync(CancellationToken ct = default);
}

/// <summary>
/// Implementación del puerto IM2mSecretHasher (Doc 09 §3.2): HMAC-SHA256 con
/// pepper del Secret Manager. La verificación en tiempo constante ocurre en el
/// agregado (CryptographicOperations.FixedTimeEquals). El pepper se resuelve una
/// vez por proceso y se cachea; su rotación es independiente y planificada (I16).
/// </summary>
public sealed class HmacM2mSecretHasher(IM2mPepperProvider pepperProvider) : IM2mSecretHasher, IDisposable
{
    private byte[]? _pepper;
    private readonly SemaphoreSlim _pepperSemaphore = new(1, 1);

    /// <summary>Libera el semáforo del pepper (el pepper en sí nunca se expone).</summary>
    public void Dispose() => _pepperSemaphore.Dispose();

    /// <summary>Inicializa el pepper al arrancar el host (fail-fast si falta).</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_pepper is not null)
        {
            return;
        }

        await _pepperSemaphore.WaitAsync(ct);
        try
        {
            _pepper ??= await pepperProvider.GetPepperAsync(ct);
        }
        finally
        {
            _pepperSemaphore.Release();
        }
    }

    public byte[] Hash(string secret)
    {
        var pepper = _pepper ?? throw new InvalidOperationException(
            "El pepper M2M no fue inicializado; invoque InitializeAsync al arrancar el host.");
        var key = pepper;
        return new HMACSHA256(key).ComputeHash(Encoding.UTF8.GetBytes(secret));
    }

    public string GenerateSecret()
    {
        // 256 bits CSPRNG codificados en Base64Url (Doc 09 §3.1).
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
