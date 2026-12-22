using System.Text.RegularExpressions;
using Cmp.Modules.Notifications.Domain;

namespace Cmp.Modules.Notifications.Application;

/// <summary>
/// Sanitizador fail-closed de payloads de notificación (Doc 15 §5.1 regla 6,
/// constitution §14 y §17.1): asuntos y cuerpos NO contienen PII ni secretos.
/// Los destinatarios se referencian por UUID v7 y el contenido del correo se genera
/// en el momento del envío; si el payload contiene un patrón prohibido, la
/// notificación se rechaza (no se persiste), igual que el sanitizador de auditoría
/// (Doc 11 §3.1) y el de incidentes (Doc 14 §4.1).
/// </summary>
public static partial class NotificationPayloadSanitizer
{
    [GeneratedRegex(@"\b(?:\d[ -]*?){13,16}\b")]
    private static partial Regex CardRegex();

    [GeneratedRegex(@"(?i)bearer\s+[a-z0-9._-]+")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)(api[_-]?key|secret|token|password|passwd|pwd)\s*[:=]\s*\S+")]
    private static partial Regex SecretRegex();

    [GeneratedRegex(@"(?i)\b(sk|pk)[-_](live|test)[-_][a-z0-9]{16,}")]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"(?i)-----BEGIN [A-Z ]+-----")]
    private static partial Regex PemRegex();

    /// <summary>Excepción de sanitización: el payload se rechaza, no se limpia (fail-closed).</summary>
    public sealed class SanitizationException(string message) : Exception(message);

    /// <summary>
    /// Valida que el texto no contenga secretos ni datos de tarjetas; devuelve el
    /// texto recortado o lanza <see cref="SanitizationException"/> (fail-closed).
    /// Nota: los correos de destinatarios jamás viajan en el payload (se resuelven
    /// por UUID v7 en el momento del envío), por lo que no se admite ningún correo
    /// en el cuerpo: es indicio de fuga de PII (constitution §14).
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
            throw new SanitizationException($"{fieldName} excede la longitud máxima (2000).");
        }

        if (CardRegex().IsMatch(value))
        {
            throw new SanitizationException($"{fieldName} contiene un patrón de tarjeta (datos restringidos, constitution §17.1).");
        }

        if (BearerRegex().IsMatch(value) || PemRegex().IsMatch(value)
            || SecretRegex().IsMatch(value) || ApiKeyRegex().IsMatch(value))
        {
            throw new SanitizationException($"{fieldName} contiene un secreto o credencial (constitution §17.2).");
        }

        return value;
    }
}
