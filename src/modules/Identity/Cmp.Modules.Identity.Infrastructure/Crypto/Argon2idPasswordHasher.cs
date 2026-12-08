using System.Security.Cryptography;
using System.Text;
using Cmp.Modules.Identity.Application;
using Isopoh.Cryptography.Argon2;
using Isopoh.Cryptography.SecureArray;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Hasher de contraseñas Argon2id con los parámetros OWASP exactos del Doc 04
/// §2.3: memoria 19 MiB (19456 KiB), iteraciones (timeCost) 2, paralelismo 1,
/// salt aleatorio de 16 bytes por usuario, salida codificada PHC. La verificación
/// usa el hash PHC completo (incluye salt y parámetros) y nunca revela la causa
/// del fallo (Doc 04 §6.2, pruebas U3/U4).
/// </summary>
public sealed class Argon2idPasswordHasher : IPasswordHasher
{
    /// <summary>Memoria OWASP: 19 MiB = 19456 KiB (Doc 04 §2.3).</summary>
    private const int MemoryCostKib = 19456;

    /// <summary>Iteraciones OWASP (Doc 04 §2.3).</summary>
    private const int TimeCost = 2;

    /// <summary>Paralelismo OWASP (Doc 04 §2.3).</summary>
    private const int Parallelism = 1;

    /// <summary>Salt aleatorio por usuario: 16 bytes (Doc 04 §2.3).</summary>
    private const int SaltSize = 16;

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        // Salt aleatorio de 16 bytes por usuario (Doc 04 §2.3); el hash PHC
        // resultante codifica salt y parámetros, lo que permite verificar.
        var config = new Argon2Config
        {
            Type = Argon2Type.HybridAddressing,
            TimeCost = TimeCost,
            MemoryCost = MemoryCostKib,
            Lanes = Parallelism,
            Threads = Parallelism,
            HashLength = 32,
            Salt = RandomNumberGenerator.GetBytes(SaltSize),
            Password = Encoding.UTF8.GetBytes(password)
        };

        return Argon2.Hash(config);
    }

    public bool Verify(string password, string phcHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        ArgumentException.ThrowIfNullOrWhiteSpace(phcHash);

        try
        {
            return Argon2.Verify(phcHash, password, SecureArray.DefaultCall);
        }
        catch (FormatException)
        {
            // Hash PHC malformado: verificación fallida sin revelar la causa.
            return false;
        }
    }
}
