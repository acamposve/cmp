using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Serialización canónica y hash SHA-256 del Sync Digest (Doc 09 §5.3): claves
/// fijas, colecciones ordenadas por identificador, JSON compacto UTF-8 y fechas
/// en epoch UTC. Cualquier cambio en los componentes cambia el digest.
/// </summary>
public static class SyncDigestCalculator
{
    public const int CurrentSchemaVersion = 1;

    public static string ComputeDigest(SyncDigestSnapshot snapshot)
        => "sha256:" + Hash(WriteCanonical(snapshot, includeEffectivePermissionsEpoch: true, permissionsFingerprint: null));

    /// <summary>Huella del estado autoritativo para detectar transiciones de epoch.</summary>
    public static string ComputeStateFingerprint(SyncDigestSnapshot snapshot, string permissionsFingerprint)
        => Hash(WriteCanonical(snapshot, includeEffectivePermissionsEpoch: false, permissionsFingerprint));

    /// <summary>Representación canónica legible de la entrada del digest (para pruebas/diagnóstico).</summary>
    public static string CanonicalJson(SyncDigestSnapshot snapshot)
        => Encoding.UTF8.GetString(WriteCanonical(snapshot, includeEffectivePermissionsEpoch: true, permissionsFingerprint: null));

    private static byte[] WriteCanonical(
        SyncDigestSnapshot snapshot, bool includeEffectivePermissionsEpoch, string? permissionsFingerprint)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("company_status", snapshot.CompanyStatus);

            writer.WritePropertyName("active_licenses");
            writer.WriteStartArray();
            foreach (var license in snapshot.ActiveLicenses
                         .OrderBy(l => l.LicenseId)
                         .ThenBy(l => l.ModuleId))
            {
                writer.WriteStartObject();
                writer.WriteString("license_id", license.LicenseId);
                writer.WriteString("module_id", license.ModuleId);
                if (license.CoverageEndAtEpoch is { } coverageEndAt)
                {
                    writer.WriteNumber("coverage_end_at", coverageEndAt);
                }
                else
                {
                    writer.WriteNull("coverage_end_at");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WritePropertyName("active_subscriptions");
            writer.WriteStartArray();
            foreach (var subscription in snapshot.ActiveSubscriptions
                         .OrderBy(s => s.SubscriptionId))
            {
                writer.WriteStartObject();
                writer.WriteString("subscription_id", subscription.SubscriptionId);
                writer.WriteString("product_id", subscription.ProductId);
                writer.WriteString("status", subscription.Status);
                writer.WriteNumber("current_period_end", subscription.CurrentPeriodEndEpoch);
                writer.WriteNumber("user_quota_limit", subscription.UserQuotaLimit);
                writer.WritePropertyName("contracted_module_ids");
                writer.WriteStartArray();
                foreach (var moduleId in subscription.ContractedModuleIds.OrderBy(m => m))
                {
                    writer.WriteStringValue(moduleId);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            if (includeEffectivePermissionsEpoch)
            {
                writer.WriteNumber("effective_permissions_epoch", snapshot.EffectivePermissionsEpoch);
            }
            else
            {
                writer.WriteString("permissions_fingerprint", permissionsFingerprint ?? string.Empty);
            }

            writer.WriteNumber("user_quota_limit", snapshot.UserQuotaLimit);
            writer.WriteNumber("schema_version", snapshot.SchemaVersion);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static string Hash(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
