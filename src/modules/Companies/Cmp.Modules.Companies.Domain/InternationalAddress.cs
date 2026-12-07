namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Dirección internacional completa (Doc 03 §2.3). Cada componente es obligatorio;
/// la dirección se normaliza recortando espacios redundantes.
/// </summary>
public sealed record InternationalAddress
{
    public const int MaxLength = 200;

    public string Value { get; }

    private InternationalAddress(string value)
    {
        Value = value;
    }

    /// <summary>Crea la dirección; nulo si algún componente falta o excede el límite.</summary>
    public static InternationalAddress? Create(string? street, string? city, string? postalCode, string? country)
    {
        if (string.IsNullOrWhiteSpace(street) || string.IsNullOrWhiteSpace(city) ||
            string.IsNullOrWhiteSpace(postalCode) || string.IsNullOrWhiteSpace(country))
        {
            return null;
        }

        var normalized = string.Join(", ", new[]
        {
            street.Trim(),
            postalCode.Trim(),
            city.Trim(),
            country.Trim()
        });

        return normalized.Length > MaxLength ? null : new InternationalAddress(normalized);
    }
}
