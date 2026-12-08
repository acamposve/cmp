namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Value Object del correo electrónico (Doc 04 §2.1). Normaliza a minúsculas y
/// recorta espacios; la validación de formato es RFC 5322 simplificada. La
/// persistencia nunca guarda este valor en claro: se cifra (AES-256-GCM) y se
/// hashea (HMAC-SHA256 con pepper) en la capa de aplicación (Doc 04 §2.2).
/// </summary>
public sealed record EmailAddress
{
    public string Value { get; }

    private EmailAddress(string value) => Value = value;

    /// <summary>Crea el VO si el email es sintácticamente válido; null en caso contrario.</summary>
    public static EmailAddress? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var normalized = input.Trim().ToLowerInvariant();
        if (normalized.Length is < 3 or > 254)
        {
            return null;
        }

        var at = normalized.IndexOf('@');
        if (at <= 0 || at == normalized.Length - 1 || normalized.Contains(' '))
        {
            return null;
        }

        var local = normalized[..at];
        var domain = normalized[(at + 1)..];

        if (local.StartsWith('.') || local.EndsWith('.') || local.Contains(".."))
        {
            return null;
        }

        if (!domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains(".."))
        {
            return null;
        }

        return new EmailAddress(normalized);
    }
}
