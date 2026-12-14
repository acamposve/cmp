using System.Text.Json;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.PublicApi;
using Npgsql;

// ============================================================================
// Verificador fuera de banda de la cadena de auditoría (Doc 11 §4.3, I17).
// Recorre cmp_audit.audit_entries desde el génesis (o --from-sequence) y
// recalcula cada EntryHash con la serialización canónica del Doc 11 §2.3 vía
// AuditChainVerifier (la misma implementación del job del Worker).
//
// Uso:
//   dotnet run --project scripts/audit-chain-verifier -- \
//     --connection-string "Host=...;Username=..." [--from-sequence N] \
//     [--to-sequence N] [--fail-on-gap] [--output-report ruta]
//
// Código de salida: 0 = cadena íntegra; 2 = cadena rota (tampering/gap);
// 3 = error de conexión o argumentos.
// ============================================================================

const int WindowSize = 10_000;

string? connectionString = null;
long? fromSequence = null;
long? toSequence = null;
var failOnGap = false;
string? outputReport = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--connection-string" when i + 1 < args.Length:
            connectionString = args[++i];
            break;
        case "--from-sequence" when i + 1 < args.Length && long.TryParse(args[++i], out var from):
            fromSequence = from;
            break;
        case "--to-sequence" when i + 1 < args.Length && long.TryParse(args[++i], out var to):
            toSequence = to;
            break;
        case "--fail-on-gap":
            failOnGap = true;
            break;
        case "--output-report" when i + 1 < args.Length:
            outputReport = args[++i];
            break;
    }
}

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("ERROR: --connection-string es obligatorio (Doc 11 §4.3).");
    return 3;
}

try
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();

    // Ventana de verificación: desde el génesis (o --from-sequence) hasta el
    // máximo sequence_number (o --to-sequence), en ventanas de 10.000 bloques.
    await using var boundsCommand = connection.CreateCommand();
    boundsCommand.CommandText = """
        SELECT COALESCE(MIN(sequence_number), 0), COALESCE(MAX(sequence_number), 0)
        FROM cmp_audit.audit_entries
        WHERE (@from IS NULL OR sequence_number >= @from)
          AND (@to IS NULL OR sequence_number <= @to)
        """;
    boundsCommand.Parameters.Add(new NpgsqlParameter<long?>("from", NpgsqlTypes.NpgsqlDbType.Bigint) { TypedValue = fromSequence });
    boundsCommand.Parameters.Add(new NpgsqlParameter<long?>("to", NpgsqlTypes.NpgsqlDbType.Bigint) { TypedValue = toSequence });

    long windowStart;
    long maxSequence;
    await using (var reader = await boundsCommand.ExecuteReaderAsync())
    {
        if (!await reader.ReadAsync())
        {
            Console.WriteLine("AUDIT-CHAIN-VERIFY: tabla vacía; nada que verificar.");
            return 0;
        }
        windowStart = await reader.GetFieldValueAsync<long>(0);
        maxSequence = await reader.GetFieldValueAsync<long>(1);
    }

    if (maxSequence == 0)
    {
        Console.WriteLine("AUDIT-CHAIN-VERIFY: tabla vacía; nada que verificar.");
        return 0;
    }

    var totalVerified = 0L;
    string? failure = null;
    Guid? brokenAtId = null;
    long brokenAtSequence = 0;

    for (var start = windowStart; start <= maxSequence; start += WindowSize)
    {
        var end = Math.Min(start + WindowSize - 1, maxSequence);

        await using var select = connection.CreateCommand();
        select.CommandText = """
            SELECT id, sequence_number, occurred_at, category, actor_type, actor_id,
                   company_id, operation, entity, entity_id,
                   before_state, after_state, origin_ip, origin_user_agent,
                   origin_host, correlation_id, previous_hash, entry_hash
            FROM cmp_audit.audit_entries
            WHERE sequence_number >= @start AND sequence_number <= @end
            ORDER BY sequence_number
            """;
        select.Parameters.AddWithValue("start", start);
        select.Parameters.AddWithValue("end", end);

        var entries = new List<AuditEntryDto>();
        await using (var reader = await select.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                entries.Add(new AuditEntryDto(
                    Id: reader.GetGuid(0),
                    SequenceNumber: reader.GetInt64(1),
                    OccurredAt: reader.GetFieldValue<DateTimeOffset>(2),
                    Category: Enum.Parse<AuditCategoryDto>(reader.GetString(3)),
                    ActorType: Enum.Parse<AuditActorTypeDto>(reader.GetString(4)),
                    ActorId: reader.GetGuid(5),
                    CompanyId: await reader.IsDBNullAsync(6) ? null : reader.GetGuid(6),
                    Operation: reader.GetString(7),
                    Entity: reader.GetString(8),
                    EntityId: reader.GetGuid(9),
                    BeforeState: await reader.IsDBNullAsync(10) ? null : JsonDocument.Parse(reader.GetString(10)),
                    AfterState: await reader.IsDBNullAsync(11) ? null : JsonDocument.Parse(reader.GetString(11)),
                    IpAddress: await reader.IsDBNullAsync(12) ? null : reader.GetString(12),
                    UserAgent: await reader.IsDBNullAsync(13) ? null : reader.GetString(13),
                    Host: reader.GetString(14),
                    CorrelationId: await reader.IsDBNullAsync(15) ? null : reader.GetGuid(15),
                    PreviousHash: reader.GetString(16),
                    EntryHash: reader.GetString(17)));
            }
        }

        var result = AuditChainVerifier.Verify(entries);
        if (!result.IsValid)
        {
            failure = result.FailureReason;
            brokenAtId = result.BrokenAtAuditId;
            brokenAtSequence = result.EntriesVerified + 1;
            break;
        }

        totalVerified += result.EntriesVerified;
        Console.WriteLine($"AUDIT-CHAIN-VERIFY: ventana {start}..{end} OK ({result.EntriesVerified} bloques).");
    }

    var isGapFailure = failure?.StartsWith("Sequence gap", StringComparison.Ordinal) == true;
    var exitCode = failure is null ? 0 : isGapFailure && !failOnGap ? 0 : 2;

    var report =
        $"""
        AUDIT-CHAIN-VERIFY REPORT
        Window:        {windowStart}..{maxSequence}
        Entries OK:    {totalVerified}
        Result:        {(failure is null ? "GREEN - chain intact" : "BROKEN")}
        Broken at:     {(brokenAtSequence > 0 ? $"sequence {brokenAtSequence}" : "n/a")}
        Entry id:      {brokenAtId?.ToString() ?? "n/a"}
        Reason:        {failure ?? "n/a"}
        """;
    Console.WriteLine(report);

    if (outputReport is not null)
    {
        await File.WriteAllTextAsync(outputReport, report + Environment.NewLine);
    }

    return exitCode;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"AUDIT-CHAIN-VERIFY ERROR: {ex.Message}");
    return 3;
}
