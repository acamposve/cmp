namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Teléfono en formato E.164: signo + seguido de 8 a 15 dígitos (Doc 03 §2.3, ITU-T E.164).
/// </summary>
public sealed record PhoneE164
{
    public string Value { get; }

    private PhoneE164(string value)
    {
        Value = value;
    }

    /// <summary>Crea el teléfono; nulo si no cumple E.164 (+ y 8-15 dígitos).</summary>
    public static PhoneE164? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var normalized = input.Trim().Replace(" ", string.Empty).Replace("-", string.Empty);

        // E.164: '+' + 8..15 dígitos (Doc 03 §2.3).
        return normalized.Length is < 9 or > 16
            ? null
            : normalized[0] == '+' && normalized[1..].All(char.IsDigit)
                ? new PhoneE164(normalized)
                : null;
    }
}
