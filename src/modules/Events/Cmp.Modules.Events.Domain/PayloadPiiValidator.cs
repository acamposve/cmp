using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Validador anti-PII del payload de eventos (Doc 10 §2.2.1, constitution §14):
/// los payloads solo contienen identificadores técnicos, enums y timestamps.
/// La presencia de PII directa (correo, teléfono, nombre) es un defecto bloqueante.
/// </summary>
public sealed partial class PayloadPiiValidator
{
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^\+[1-9]\d{7,14}$")]
    private static partial Regex PhonePattern();

    /// <summary>Claves que denotan PII directa (insensible a mayúsculas).</summary>
    private static readonly string[] PiiKeys =
    [
        "email", "e_mail", "correo", "phone", "telefono", "mobile",
        "fullname", "full_name", "firstname", "first_name", "lastname",
        "last_name", "displayname", "display_name", "address", "birthdate",
    ];

    /// <summary>
    /// Valida el payload recursivamente; lanza <see cref="PayloadPiiViolationException"/>
    /// si detecta PII directa. El mensaje nunca incluye el valor ofensivo (constitution §17.1).
    /// </summary>
    public static void Validate(JsonDocument payload)
    {
        ValidateElement(payload.RootElement, string.Empty);
    }

    private static void ValidateElement(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var keyPath = string.IsNullOrEmpty(path) ? property.Name : $"{path}.{property.Name}";
                    if (PiiKeys.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        throw new PayloadPiiViolationException(
                            $"El payload contiene PII directa en la clave '{keyPath}' (Doc 10 §2.2.1).");
                    }

                    ValidateElement(property.Value, keyPath);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    ValidateElement(item, path);
                }

                break;
            case JsonValueKind.String:
                var value = element.GetString() ?? string.Empty;
                if (EmailPattern().IsMatch(value) || PhonePattern().IsMatch(value))
                {
                    throw new PayloadPiiViolationException(
                        $"El payload contiene un valor con forma de PII en '{path}' (Doc 10 §2.2.1).");
                }

                break;
        }
    }
}

/// <summary>Violación anti-PII del payload (Doc 10 §2.2.1).</summary>
public sealed class PayloadPiiViolationException(string message) : InvalidOperationException(message);
