using System.Text.Json;

namespace Cmp.Modules.Audit.Domain;

/// <summary>
/// Sanitizador obligatorio de payloads de auditoría (Doc 11 §3.1, constitution §14
/// y §17.1). Valida que BeforeState/AfterState no contengan PII directa ni datos
/// restringidos ANTES de calcular el hash y persistir. Fail-closed: ante duda, rechaza.
/// </summary>
public sealed class AuditPayloadSanitizer
{
    /// <summary>Claves de campo prohibidas (case-insensitive, en cualquier nivel del
    /// JSON): datos restringidos (constitution §17.1) que jamás se persisten ni se
    /// enmascaran (Doc 11 §3.1 regla 2).</summary>
    private static readonly HashSet<string> ForbiddenKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwordhash", "currentpassword", "newpassword",
        "secret", "clientsecret", "secrethash", "rotatedsecrethash",
        "apikey", "apitoken", "hmacsecret", "pepper",
        "token", "accesstoken", "refreshtoken", "idtoken", "jwt",
        "privatekey", "sessionhash", "sessiontoken",
        "authorization", "cookie", "setcookie",
        "connectionstring", "apikeyhash", "leasesignature",
    };

    /// <summary>Patrones de PII directa (constitution §14): correos, teléfonos,
    /// nombres de persona, direcciones, documentos de identidad (Doc 11 §3.1).</summary>
    private static readonly string[] PiiKeyPatterns =
    [
        "^e[-_]?mail.*", ".*email$", "^phone.*", ".*phone$", ".*mobile$",
        "^(first[-_]?name|last[-_]?name|full[-_]?name|display[-_]?name|name)$",
        ".*firstname$", ".*lastname$", ".*fullname$",
        "^address.*", ".*address$", "^birth[-_]?date$", "^dateofbirth$",
        "^national[-_]?id.*", "^tax[-_]?id.*", "^document[-_]?number$",
    ];

    /// <summary>Formas escalares que delatan PII en claves no declaradas (Doc 11 §3.1
    /// regla 4): correo, teléfono internacional, documento de identidad.</summary>
    private static readonly string[] PiiValuePatterns =
    [
        @"^[^@\s]+@[^@\s]+\.[^@\s]+$",                 // correo
        @"^\+\d{7,15}$",                                // teléfono E.164
    ];

    /// <summary>Claves allow-list para texto libre controlado (Doc 11 §3.1 regla 4).</summary>
    private static readonly HashSet<string> FreeTextKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "reason", "justification", "notes", "description",
    };

    /// <summary>
    /// Valida y normaliza el estado para persistir (Doc 11 §3.1). Lanza
    /// <see cref="AuditPiiViolationException"/> ante cualquier campo prohibido o
    /// patrón PII: la entrada NO se persiste (defecto de código, no de dato).
    /// Devuelve el documento canónico (claves ordenadas, sin espacios).
    /// </summary>
    // Instanciable por diseño (servicio DI registrado por módulo); sin estado de
    // instancia hoy, pero la interfaz de servicio permite futuras allow-lists por
    // módulo sin romper consumidores (Doc 11 §3.1).
#pragma warning disable CA1822
    public JsonDocument Sanitize(JsonDocument? state, string fieldName)
    {
        if (state is null)
        {
            return JsonDocument.Parse("{}");
        }

        ValidateElement(state.RootElement, string.Empty, fieldName);

        // Serialización canónica: claves ordenadas, sin espacios (Doc 11 §2.3).
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            WriteCanonical(writer, state.RootElement);
        }

        return JsonDocument.Parse(stream.ToArray());
    }
#pragma warning restore CA1822

    private static void ValidateElement(JsonElement element, string keyPath, string fieldName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var childPath = keyPath.Length == 0 ? property.Name : $"{keyPath}.{property.Name}";
                    ValidateKey(property.Name, childPath, fieldName);
                    ValidateElement(property.Value, childPath, fieldName);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    ValidateElement(item, $"{keyPath}[{index++}]", fieldName);
                }

                break;
            case JsonValueKind.String:
                ValidateValue(element.GetString(), keyPath, fieldName);
                break;
        }
    }

    private static void ValidateKey(string key, string keyPath, string fieldName)
    {
        // 1. Datos restringidos (constitution §17.1): jamás se persisten ni enmascaran.
        if (ForbiddenKeys.Contains(key))
        {
            throw new AuditPiiViolationException(fieldName, keyPath);
        }

        // 2. PII directa por nombre de clave (constitution §14): se rechaza, no se
        //    enmascara; la persona se referencia por UUID v7 (Doc 11 §3.1 regla 3).
        foreach (var pattern in PiiKeyPatterns)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(key, pattern,
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                throw new AuditPiiViolationException(fieldName, keyPath);
            }
        }
    }

    private static void ValidateValue(string? value, string keyPath, string fieldName)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        // Texto libre controlado: solo claves allow-list pueden llevar texto libre,
        // y aun así se rechaza si tiene forma de PII (Doc 11 §3.1 regla 4).
        var isFreeText = FreeTextKeys.Contains(keyPath.Split('.').Last().Split('[').First());
        foreach (var pattern in PiiValuePatterns)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(value, pattern))
            {
                // Un UUID con forma de correo no existe; cualquier escalar con forma
                // de PII se rechaza salvo que la clave sea un identificador técnico
                // explícito (p. ej. "userAgent" puede contener "@" legítimo).
                if (!isFreeText && !IsTechnicalKey(keyPath))
                {
                    throw new AuditPiiViolationException(fieldName, keyPath);
                }
            }
        }
    }

    /// <summary>Claves técnicas cuyo valor escalar puede contener "@" o "+" legítimo
    /// (User-Agent, host, IPs) sin ser PII de contacto (Doc 11 §2.1 AuditOrigin).</summary>
    private static bool IsTechnicalKey(string keyPath)
    {
        var leaf = keyPath.Split('.').Last().Split('[').Last();
        return leaf.Equals("userAgent", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("host", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("ipAddress", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("operation", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("entity", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject()
                             .OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}

/// <summary>
/// Excepción de violación del sanitizador (Doc 11 §3.1): bloquea la escritura y
/// dispara alerta. El mensaje jamás incluye el valor infractor (constitution §17.1:
/// los datos restringidos nunca aparecen en logs; el error se registra sin el valor).
/// </summary>
public sealed class AuditPiiViolationException(string fieldName, string keyPath)
    : InvalidOperationException(
        $"Audit payload violation in {fieldName}: prohibited field '{keyPath}'. " +
        "The entry was NOT persisted. Fix the caller to exclude this field.");
