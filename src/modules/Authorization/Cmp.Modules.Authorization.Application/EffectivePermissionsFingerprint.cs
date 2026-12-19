using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application;

/// <summary>
/// Huella canónica del estado de permisos efectivos de una empresa para un
/// producto (Doc 09 §5.3): asignaciones de rol, permisos de esos roles y overrides
/// vigentes. El Sync Digest solo expone el epoch derivado, nunca la lista completa.
/// </summary>
public static class EffectivePermissionsFingerprint
{
    public static string Compute(
        IReadOnlyCollection<MembershipProductRole> assignments,
        IReadOnlyCollection<RolePermissionGrant> rolePermissions,
        IReadOnlyCollection<MembershipPermissionOverride> overrides,
        DateTimeOffset nowUtc)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();

            writer.WritePropertyName("assignments");
            writer.WriteStartArray();
            foreach (var assignment in assignments
                         .OrderBy(a => a.MembershipId)
                         .ThenBy(a => a.RoleId.Value))
            {
                writer.WriteStartObject();
                writer.WriteString("membership_id", assignment.MembershipId);
                writer.WriteString("role_id", assignment.RoleId.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WritePropertyName("role_permissions");
            writer.WriteStartArray();
            foreach (var permission in rolePermissions
                         .OrderBy(p => p.RoleId.Value)
                         .ThenBy(p => p.Permission.Value, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("role_id", permission.RoleId.Value);
                writer.WriteString("permission", permission.Permission.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WritePropertyName("overrides");
            writer.WriteStartArray();
            foreach (var item in overrides
                         .Where(o => o.IsVigent(nowUtc))
                         .OrderBy(o => o.MembershipId)
                         .ThenBy(o => o.Permission.Value, StringComparer.Ordinal)
                         .ThenBy(o => o.Effect.ToString(), StringComparer.Ordinal)
                         .ThenBy(o => o.ExpiresAt?.ToUnixTimeSeconds() ?? long.MaxValue))
            {
                writer.WriteStartObject();
                writer.WriteString("membership_id", item.MembershipId);
                writer.WriteString("permission", item.Permission.Value);
                writer.WriteString("effect", item.Effect.ToString());
                if (item.ExpiresAt is { } expiresAt)
                {
                    writer.WriteNumber("expires_at", expiresAt.ToUnixTimeSeconds());
                }
                else
                {
                    writer.WriteNull("expires_at");
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var hash = SHA256.HashData(stream.ToArray());
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
