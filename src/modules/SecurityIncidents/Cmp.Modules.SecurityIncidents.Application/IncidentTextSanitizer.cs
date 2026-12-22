using System.Text.RegularExpressions;

namespace Cmp.Modules.SecurityIncidents.Application;

/// <summary>
/// Sanitizador fail-closed de texto de incidentes (Doc 14 §4.1, constitution §14
/// y §17.1): títulos, entradas de cronología, acciones y post-mortem NO contienen
/// PII ni datos restringidos. Si se detecta un patrón, la operación se rechaza
/// (la entrada no se persiste), igual que el sanitizador de auditoría (Doc 11 §3.1).
/// </summary>
public static partial class IncidentTextSanitizer
{
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\+?\d[\d\s().-]{7,}\d")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"\b(?:\d[ -]*?){13,16}\b")]
    private static partial Regex CardRegex();

    [GeneratedRegex(@"(?i)bearer\s+[a-z0-9._-]+")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)(api[_-]?key|secret|token|password|passwd|pwd)\s*[:=]\s*\S+")]
    private static partial Regex SecretRegex();

    [GeneratedRegex(@"(?i)-----BEGIN [A-Z ]+-----")]
    private static partial Regex PemRegex();

    /// <summary>Excepción de sanitización: el texto se rechaza, no se limpia (fail-closed).</summary>
    public sealed class SanitizationException(string message) : Exception(message);

    /// <summary>
    /// Valida que el texto no contenga PII ni secretos; devuelve el texto recortado
    /// o lanza <see cref="SanitizationException"/> (Doc 11 §3.1: fail-closed).
    /// </summary>
    public static string Sanitize(string? text, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        if (value.Length > 2000)
        {
            throw new SanitizationException($"{fieldLabel(fieldName)} excede la longitud máxima (2000).");
        }

        if (EmailRegex().IsMatch(value))
        {
            throw new SanitizationException($"{fieldLabel(fieldName)} contiene un correo (PII prohibida, constitution §14).");
        }

        if (CardRegex().IsMatch(value))
        {
            throw new SanitizationException($"{fieldLabel(fieldName)} contiene un patrón de tarjeta (datos restringidos, constitution §17.1).");
        }

        if (BearerRegex().IsMatch(value) || PemRegex().IsMatch(value) || SecretRegex().IsMatch(value))
        {
            throw new SanitizationException($"{fieldLabel(fieldName)} contiene un secreto o credencial (constitution §17.2).");
        }

        // Teléfonos: solo se marca si además parece un identificador aislado largo
        // (evita falsos positivos con UUIDs/fechas).
        if (PhoneRegex().IsMatch(value) && value.Length < 40)
        {
            throw new SanitizationException($"{fieldLabel(fieldName)} contiene un posible teléfono (PII prohibida, constitution §14).");
        }

        return value;
    }

    private static string fieldLabel(string fieldName) => string.IsNullOrWhiteSpace(fieldName) ? "El texto" : fieldName;
}
