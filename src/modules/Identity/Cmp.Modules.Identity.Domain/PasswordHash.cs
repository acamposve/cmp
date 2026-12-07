namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Value Object del hash de contraseña Argon2id (Doc 04 §2.3). El valor es la
/// cadena codificada PHC completa (incluye salt y parámetros), producida por
/// <c>IPasswordHasher</c>. Nunca se persiste la contraseña en claro.
/// </summary>
public sealed record PasswordHash
{
    public string Value { get; }

    private PasswordHash(string value) => Value = value;

    /// <summary>Crea el VO si la cadena PHC es no vacía y de longitud razonable.</summary>
    public static PasswordHash? Create(string? phcString)
    {
        if (string.IsNullOrWhiteSpace(phcString) || phcString.Length is < 20 or > 512)
        {
            return null;
        }

        // Formato PHC: $argon2id$v=19$m=19456,t=2,p=1$<salt>$<hash>
        if (!phcString.StartsWith("$argon2id$", StringComparison.Ordinal))
        {
            return null;
        }

        return new PasswordHash(phcString);
    }
}
