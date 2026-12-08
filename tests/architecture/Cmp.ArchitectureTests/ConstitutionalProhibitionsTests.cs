using System.Reflection;
using Xunit;

namespace Cmp.ArchitectureTests;

/// <summary>
/// Prohibiciones constitucionales no negociables:
/// - I-1 (constitution §2.2, Doc 08 §3): cero campos monetarios en dominio, contratos o eventos.
/// - constitution §13.1, Doc 12 §2.2: cero contenido binario (byte[]) en entidades, salvo hashes.
/// - Doc 09 §4: DTOs de PublicApi inmutables (sealed record o sin setters públicos).
/// </summary>
public class ConstitutionalProhibitionsTests
{
    /// <summary>Nombres financieros prohibidos (constitution §2.2, Doc 08 §3 I-1).</summary>
    private static readonly string[] ForbiddenMoneyProperties =
    [
        "Amount", "Price", "Currency", "Tax", "Subtotal", "TotalAmount",
        "Balance", "Discount", "PaymentMethod", "ExchangeRate"
    ];

    /// <summary>Hashes criptográficos permitidos como byte[] (Doc 12 §2.2, constitution §13.1).</summary>
    private static readonly string[] AllowedHashProperties =
    [
        "SecretHash", "RotatedSecretHash", "EmailHash", "Sha256Hash", "PasswordHash", "Hash",
        // Doc 04 §2.2: PII cifrada (AES-256-GCM) y hashes de tokens en Identity.
        // El ciphertext es la única forma permitida de persistir PII (Doc 04 §2.2);
        // el contenido descifrado jamás se persiste (Doc 04 §6.2).
        "EmailCiphertext", "DisplayNameCiphertext", "SecretCiphertext", "TokenHash"
    ];

    private static string FormatOffenders(IEnumerable<string> offenders) => string.Join(", ", offenders);

    [Fact]
    public void NoForbiddenMoneyPropertyNamesAnywhereInSolution()
    {
        var offenders = new List<string>();

        foreach (var module in CmpModules.Names)
        {
            foreach (var layer in new[] { "Domain", "Application", "Infrastructure", "PublicApi" })
            {
                var assembly = Assembly.Load($"Cmp.Modules.{module}.{layer}");
                foreach (var type in assembly.GetTypes().Where(t => t.IsVisible))
                {
                    foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (ForbiddenMoneyProperties.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            offenders.Add($"{type.Name}.{property.Name}");
                        }
                    }
                }
            }
        }

        // BuildingBlocks también: ningún contrato base introduce campos monetarios.
        foreach (var buildingBlock in new[] { "Domain", "Application", "Contracts", "EventContracts", "Infrastructure" })
        {
            var assembly = Assembly.Load($"Cmp.BuildingBlocks.{buildingBlock}");
            foreach (var type in assembly.GetTypes().Where(t => t.IsVisible))
            {
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (ForbiddenMoneyProperties.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        offenders.Add($"{type.Name}.{property.Name}");
                    }
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"I-1 (constitution §2.2, Doc 08 §3): propiedades monetarias prohibidas: {FormatOffenders(offenders)}");
    }

    [Fact]
    public void NoByteArrayDocumentContentInEntities()
    {
        foreach (var module in CmpModules.Names)
        {
            foreach (var layer in new[] { "Domain", "Infrastructure" })
            {
                var assembly = Assembly.Load($"Cmp.Modules.{module}.{layer}");
                foreach (var type in assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract))
                {
                    foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (property.PropertyType != typeof(byte[]))
                        {
                            continue;
                        }

                        var isAllowedHash = AllowedHashProperties.Contains(property.Name, StringComparer.OrdinalIgnoreCase);
                        Assert.True(
                            isAllowedHash,
                            $"constitution §13.1 / Doc 12 §2.2: '{type.Name}.{property.Name}' es byte[] (BYTEA). " +
                            "El contenido binario reside exclusivamente en Object Storage; solo se permiten hashes criptográficos explícitos.");
                    }
                }
            }
        }
    }

    [Fact]
    public void PublicApiDtosAreImmutable()
    {
        var offenders = new List<string>();

        foreach (var module in CmpModules.Names)
        {
            var assembly = Assembly.Load($"Cmp.Modules.{module}.PublicApi");
            foreach (var type in assembly.GetTypes().Where(t => t.IsVisible && t.IsClass))
            {
                // Detección de record: el compilador genera get_EqualityContract (y
                // <Clone>$ solo si el assembly usa 'with'); get_EqualityContract es
                // estable para records posicionales y con propiedades init.
                var isSealedRecord = type.IsSealed
                    && type.GetMethod("get_EqualityContract", BindingFlags.NonPublic | BindingFlags.Instance) is not null;

                if (isSealedRecord)
                {
                    continue;
                }

                // Tipos no-record: sin setters públicos (inmutabilidad).
                var mutableSetters = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.SetMethod is { } setter && setter.IsPublic)
                    .ToList();

                if (mutableSetters.Count > 0)
                {
                    offenders.Add($"{type.Name} (setters: {string.Join(", ", mutableSetters.Select(p => p.Name))})");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"Doc 09 §4: DTOs de PublicApi deben ser sealed record o inmutables: {FormatOffenders(offenders)}");
    }
}
