namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Redactor de telemetría (Doc 15 §4.1, Doc 11 §3.1): bloquea claves sensibles
/// (tokens, secretos, credenciales) en logs y atributos de telemetría. Su presencia
/// en claro es defecto bloqueante (constitution §14, §17.1).
/// </summary>
public sealed class TelemetryRedactor
{
    /// <summary>Claves prohibidas (comparación insensible a mayúsculas y por contención).</summary>
    private static readonly string[] SensitiveKeys =
    [
        "password",
        "secret",
        "token",
        "authorization",
        "cookie",
        "privatekey",
        "private_key",
        "api_key",
        "apikey",
        "credential"
    ];

    /// <summary>Valor sustituto que nunca revela el dato original.</summary>
    public const string RedactedValue = "[REDACTED]";

    /// <summary>Determina si una clave es sensible (contención insensible a mayúsculas).</summary>
    public static bool IsSensitiveKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var normalized = key.Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty);
        normalized = normalized.ToLowerInvariant();

        return SensitiveKeys.Any(sensitive => normalized.Contains(sensitive, StringComparison.Ordinal));
    }

    /// <summary>Devuelve el valor redactado si la clave es sensible; si no, el valor original.</summary>
    public static string Redact(string? key, string? value)
        => IsSensitiveKey(key) ? RedactedValue : (value ?? string.Empty);
}
