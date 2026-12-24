using System.Text.Json;
using Cmp.Modules.Audit.Domain;
using Npgsql;

// ============================================================================
// Seeder del simulacro PITR (W4-T8, Doc 15 §3.2). Inserta:
//   - N bloques de auditoría con hashes encadenados REALES (misma fórmula
//     SHA-256 del Doc 11 §2.3 que AuditChainVerifier) antes del target.
//   - Un usuario víctima con clave individual referenciada (la clave vive en
//     el almacén de secretos EXTERNO, simulado con un bucket MinIO; el Secret
//     Manager de producción nunca se incluye en los respaldos de BD, Doc 15 §3).
//
// Uso:
//   dotnet run --project scripts/pitr-drill-seeder -- \
//     --connection-string "Host=...;Username=cmp_migrator;..." \
//     --pre-target-entries 3 --victim-user <uuid>
// ============================================================================

string? connectionString = null;
var preTargetEntries = 3;
string? victimUser = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--connection-string" when i + 1 < args.Length:
            connectionString = args[++i];
            break;
        case "--pre-target-entries" when i + 1 < args.Length && int.TryParse(args[++i], out var n):
            preTargetEntries = n;
            break;
        case "--victim-user" when i + 1 < args.Length:
            victimUser = args[++i];
            break;
    }
}

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("ERROR: --connection-string es obligatorio.");
    return 3;
}

await using var connection = new NpgsqlConnection(connectionString);
await connection.OpenAsync();

// ---------------------------------------------------------------------------
// 1. Usuario víctima (activo, con clave individual referenciada por key_id).
// ---------------------------------------------------------------------------
var victimId = Guid.Parse(victimUser ?? throw new ArgumentException("--victim-user es obligatorio"));
await using (var cmd = connection.CreateCommand())
{
    cmd.CommandText = """
        INSERT INTO cmp_identity.users
          (id, email_hash, email_ciphertext, email_key_id, display_name_ciphertext,
           display_name_key_id, password_hash, status, mfa_enrollment_state, registered_at)
        VALUES (@id, @emailHash, @emailCipher, @keyId,
                @displayNameCipher, @keyId,
                'drill-no-real-hash', 1, 0, now())
        ON CONFLICT (id) DO NOTHING
        """;
    cmd.Parameters.AddWithValue("id", victimId);
    cmd.Parameters.AddWithValue("keyId", $"uk-{victimId:N}");
    cmd.Parameters.AddWithValue("emailHash", NpgsqlTypes.NpgsqlDbType.Bytea, new byte[] { 1, 2, 3, 4 });
    cmd.Parameters.AddWithValue("emailCipher", NpgsqlTypes.NpgsqlDbType.Bytea, new byte[] { 5, 6, 7, 8 });
    cmd.Parameters.AddWithValue("displayNameCipher", NpgsqlTypes.NpgsqlDbType.Bytea, new byte[] { 9, 9, 9 });
    await cmd.ExecuteNonQueryAsync();
}

// ---------------------------------------------------------------------------
// 2. Bloques de auditoría encadenados con hashes reales (Doc 11 §2.3).
//    EntryHash_n = SHA-256(PreviousHash_n || CanonicalSerialize(Entry_n)).
//    El occurredAt de la serialización DEBE ser el mismo que se persiste.
// ---------------------------------------------------------------------------
var previousHash = AuditChain.GenesisHash;

for (var sequence = 1; sequence <= preTargetEntries; sequence++)
{
    var entryId = Guid.CreateVersion7();
    var entityId = Guid.CreateVersion7();
    var now = DateTimeOffset.UtcNow;
    var occurredAt = new DateTimeOffset(now.Ticks - (now.Ticks % 10), TimeSpan.Zero);
    const string category = "System";
    const string actorType = "System";
    var actorId = Guid.Empty;
    const string operation = "Drill.PreRestore";
    const string entity = "drill";
    const string host = "pitr-drill";

    // Serialización canónica EXACTA del Doc 11 §2.3 vía la implementación real.
    var canonical = CanonicalJson.Serialize(
        entryId, sequence, occurredAt,
        category, actorType, actorId, companyId: null, correlationId: null,
        operation, entity, entityId,
        beforeState: null,
        afterState: JsonDocument.Parse("""{"note":"pre-target"}"""),
        originIpAddress: "127.0.0.1",
        originUserAgent: "pitr-drill",
        originHost: host);

    var entryHash = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(previousHash + canonical)))
        .ToLowerInvariant();

    await using var cmd = connection.CreateCommand();
    cmd.CommandText = """
        INSERT INTO cmp_audit.audit_entries
          (id, sequence_number, occurred_at, category, actor_type, actor_id, company_id,
           operation, entity, entity_id, before_state, after_state, origin_ip,
           origin_user_agent, origin_host, correlation_id, previous_hash, entry_hash)
        VALUES (@id, @seq, @occurredAt, @category, @actorType, @actorId, NULL,
                @operation, @entity, @entityId, NULL, @afterState::jsonb, '127.0.0.1',
                'pitr-drill', @host, NULL, @previousHash, @entryHash)
        """;
    cmd.Parameters.AddWithValue("id", entryId);
    cmd.Parameters.AddWithValue("seq", (long)sequence);
    cmd.Parameters.AddWithValue("occurredAt", occurredAt);
    cmd.Parameters.AddWithValue("category", category);
    cmd.Parameters.AddWithValue("actorType", actorType);
    cmd.Parameters.AddWithValue("actorId", actorId);
    cmd.Parameters.AddWithValue("operation", operation);
    cmd.Parameters.AddWithValue("entity", entity);
    cmd.Parameters.AddWithValue("entityId", entityId);
    cmd.Parameters.AddWithValue("afterState", """{"note":"pre-target"}""");
    cmd.Parameters.AddWithValue("host", host);
    cmd.Parameters.AddWithValue("previousHash", previousHash);
    cmd.Parameters.AddWithValue("entryHash", entryHash);
    await cmd.ExecuteNonQueryAsync();

    previousHash = entryHash;
}

// Actualizar la cabeza de la cadena (Doc 11 §2.4).
await using (var cmd = connection.CreateCommand())
{
    cmd.CommandText = """
        INSERT INTO cmp_audit.audit_chain_heads (id, last_sequence, last_entry_hash, updated_at)
        VALUES (1, @seq, @hash, now())
        ON CONFLICT (id) DO UPDATE SET
          last_sequence = EXCLUDED.last_sequence,
          last_entry_hash = EXCLUDED.last_entry_hash,
          updated_at = now()
        """;
    cmd.Parameters.AddWithValue("seq", (long)preTargetEntries);
    cmd.Parameters.AddWithValue("hash", previousHash);
    await cmd.ExecuteNonQueryAsync();
}

Console.WriteLine($"SEEDER: {preTargetEntries} bloques encadenados insertados; usuario víctima {victimId} creado.");
return 0;
