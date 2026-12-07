namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Código de país ISO 3166-1 alpha-2: exactamente 2 letras mayúsculas (Doc 03 §2.3).
/// </summary>
public sealed record CountryCode
{
    public string Value { get; }

    private CountryCode(string value)
    {
        Value = value;
    }

    /// <summary>Crea el código de país; nulo si no cumple ISO 3166-1 alpha-2.</summary>
    public static CountryCode? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length != 2)
        {
            return null;
        }

        var normalized = input.Trim().ToUpperInvariant();

        return normalized.All(char.IsLetter) && normalized.All(char.IsAscii)
            ? new CountryCode(normalized)
            : null;
    }
}
