using System.Text.RegularExpressions;

namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Email de contacto (RFC 5322, normalizado en minúsculas, Doc 03 §2.3).
/// </summary>
public sealed record EmailAddress
{
    /// <summary>Regex RFC 5322 simplificada: local@domain.tld sin espacios.</summary>
    private static readonly Regex Rfc5322Pattern = new(
        @"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)+$",
        RegexOptions.Compiled,
        matchTimeout: TimeSpan.FromMilliseconds(250));

    public string Value { get; }

    private EmailAddress(string value)
    {
        Value = value;
    }

    /// <summary>Crea el email; nulo si no cumple RFC 5322.</summary>
    public static EmailAddress? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var normalized = input.Trim().ToLowerInvariant();

        return Rfc5322Pattern.IsMatch(normalized)
            ? new EmailAddress(normalized)
            : null;
    }
}
