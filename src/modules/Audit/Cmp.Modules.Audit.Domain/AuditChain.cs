using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cmp.Modules.Audit.Domain;

/// <summary>
/// Serialización canónica determinista (Doc 11 §2.3): propiedades en orden
/// lexicográfico fijo, timestamps ISO 8601 UTC con precisión de milisegundos,
/// JSONB con claves ordenadas y sin espacios, null explícito para campos
/// ausentes, UTF-8 sin BOM. La misma entrada produce siempre los mismos bytes.
/// </summary>
public static class CanonicalJson
{
    /// <summary>Serializa el bloque de auditoría de forma determinista (Doc 11 §2.3).</summary>
    public static string Serialize(
        Guid id,
        long sequenceNumber,
        DateTimeOffset occurredAt,
        string category,
        string actorType,
        Guid actorId,
        Guid? companyId,
        Guid? correlationId,
        string operation,
        string entity,
        Guid entityId,
        JsonDocument? beforeState,
        JsonDocument? afterState,
        string? originIpAddress,
        string? originUserAgent,
        string originHost)
    {
        // occurredAt en ISO 8601 UTC con precisión de milisegundos (Doc 11 §2.3).
        var occurredAtUtc = occurredAt.ToUniversalTime()
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["actorId"] = actorId.ToString(),
            ["actorType"] = actorType,
            ["afterState"] = afterState is null ? null : ToCanonicalElement(afterState),
            ["beforeState"] = beforeState is null ? null : ToCanonicalElement(beforeState),
            ["category"] = category,
            ["companyId"] = companyId?.ToString(),
            ["correlationId"] = correlationId?.ToString(),
            ["entity"] = entity,
            ["entityId"] = entityId.ToString(),
            ["id"] = id.ToString(),
            ["occurredAt"] = occurredAtUtc,
            ["operation"] = operation,
            ["originHost"] = originHost,
            ["originIpAddress"] = originIpAddress,
            ["originUserAgent"] = originUserAgent,
            ["sequenceNumber"] = sequenceNumber,
        };

        return SerializeElement(payload);
    }

    /// <summary>Convierte un JsonDocument a su forma canónica: claves ordenadas
    /// lexicográficamente, sin espacios, null explícito (Doc 11 §2.3).</summary>
    private static JsonElement ToCanonicalElement(JsonDocument document)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            WriteCanonical(writer, document.RootElement);
        }

        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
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

    private static string SerializeElement(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, SkipValidation = false }))
        {
            WriteCanonical(writer, element);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string SerializeElement(Dictionary<string, object?> payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in payload.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(key);
                switch (value)
                {
                    case null:
                        writer.WriteNullValue();
                        break;
                    case string text:
                        writer.WriteStringValue(text);
                        break;
                    case long number:
                        writer.WriteNumberValue(number);
                        break;
                    case JsonElement element:
                        WriteCanonical(writer, element);
                        break;
                    default:
                        writer.WriteStringValue(value.ToString());
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>
/// Encadenamiento criptográfico de la auditoría (Doc 11 §2.3, constitution §14):
/// EntryHash_n = SHA-256(PreviousHash_n || CanonicalSerialize(Entry_n)).
/// </summary>
public static class AuditChain
{
    /// <summary>Hash génesis: SHA-256("CMP-AUDIT-CHAIN-v1-GENESIS"), constante y
    /// conocido, punto de partida determinista de la cadena (Doc 11 §2.3).</summary>
    public static readonly string GenesisHash =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("CMP-AUDIT-CHAIN-v1-GENESIS")))
            .ToLowerInvariant();

    /// <summary>Calcula el hash encadenado de un bloque (Doc 11 §2.3).</summary>
    public static string ComputeEntryHash(string previousHash, AuditEntry entry)
    {
        var canonical = CanonicalJson.Serialize(
            entry.Id.Value,
            entry.SequenceNumber,
            entry.OccurredAt,
            entry.Category.ToString(),
            entry.ActorType.ToString(),
            entry.ActorId,
            entry.CompanyId,
            entry.CorrelationId,
            entry.Operation,
            entry.Entity,
            entry.EntityId,
            entry.BeforeState,
            entry.AfterState,
            entry.Origin.IpAddress,
            entry.Origin.UserAgent,
            entry.Origin.Host);

        var block = string.Concat(previousHash, canonical);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(block)))
            .ToLowerInvariant();
    }
}
