using System.Globalization;
using Cmp.Modules.Audit.Domain;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// Gestor de particiones mensuales (Doc 11 §2.2): crea con antelación las
/// particiones del mes actual y los 3 siguientes. Invocado por Cmp.Worker en
/// cada arranque. La purga por retención usa DETACH PARTITION (jamás DELETE),
/// únicamente con la cadena verificada en verde, el checkpoint anclado y sin
/// incidente de cadena abierto (Doc 11 §6.2 reglas 1-3).
/// </summary>
public sealed partial class AuditPartitionManager(NpgsqlDataSource dataSource, ILogger<AuditPartitionManager> logger)
{
    /// <summary>Meses de antelación con los que se crean particiones (Doc 11 §2.2).</summary>
    public const int MonthsAhead = 3;

    [LoggerMessage(Level = LogLevel.Debug,
        Message = "Audit partition {Partition} ensured.")]
    private static partial void LogPartitionEnsured(ILogger logger, string partition);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Audit partition {Partition} detached after retention expiry (checkpoint {Sequence} anchored).")]
    private partial void LogPartitionPurged(string partition, long sequence);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Audit partition {Partition} purge blocked: {Reason}")]
    private partial void LogPurgeBlocked(string partition, string reason);

    /// <summary>Garantiza las particiones del mes actual y los {MonthsAhead} siguientes.</summary>
    public async Task EnsurePartitionsAsync(CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var now = DateTime.UtcNow;

        for (var offset = 0; offset <= MonthsAhead; offset++)
        {
            var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc)
                .AddMonths(offset);
            var monthEnd = monthStart.AddMonths(1);
            var partitionName = $"audit_entries_{monthStart.ToString("yyyy_MM", CultureInfo.InvariantCulture)}";

            await using var command = connection.CreateCommand();
            command.CommandText = string.Create(CultureInfo.InvariantCulture,
                $"CREATE TABLE IF NOT EXISTS cmp_audit.{partitionName} PARTITION OF cmp_audit.audit_entries FOR VALUES FROM ('{monthStart:yyyy-MM-dd HH:mm:ss}') TO ('{monthEnd:yyyy-MM-dd HH:mm:ss}')");

            await command.ExecuteNonQueryAsync(ct);
            LogPartitionEnsured(logger, partitionName);
        }
    }

    /// <summary>
    /// Ancla el checkpoint de la partición (Doc 11 §6.2 regla 1b): persiste el
    /// último sequence_number verificado en verde y su EntryHash en
    /// cmp_audit.chain_checkpoints antes de cualquier DETACH PARTITION.
    /// </summary>
    public async Task AnchorCheckpointAsync(
        string partitionName, long lastSequence, string lastEntryHash, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO cmp_audit.chain_checkpoints (partition_name, last_sequence, last_entry_hash, verified_at)
            VALUES (@partition, @sequence, @hash, now())
            ON CONFLICT (partition_name) DO UPDATE
            SET last_sequence = EXCLUDED.last_sequence,
                last_entry_hash = EXCLUDED.last_entry_hash,
                verified_at = EXCLUDED.verified_at
            """;
        command.Parameters.AddWithValue("partition", partitionName);
        command.Parameters.AddWithValue("sequence", lastSequence);
        command.Parameters.AddWithValue("hash", lastEntryHash);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Purga por retención (Doc 11 §6.2): DETACH PARTITION de las particiones
    /// vencidas, exclusivamente cuando la guardia de purga lo autoriza
    /// (cadena en verde + checkpoint anclado + sin incidente abierto).
    /// Requiere conexión con privilegio de propietario (rol de mantenimiento,
    /// no el rol de aplicación: DETACH PARTITION exige ser owner, Doc 11 §6.2).
    /// </summary>
    /// <param name="maintenanceConnectionString">Cadena de conexión del rol de mantenimiento (owner de las particiones).</param>
    /// <param name="policy">Política de retención vigente por categoría.</param>
    /// <param name="partitionCategory">Categoría dominante de la partición (la retención se evalúa por categoría).</param>
    /// <param name="chainVerifiedGreen">Resultado de la última verificación de la ventana.</param>
    /// <param name="openIncident">Incidente de cadena abierto, si existe.</param>
    public async Task<IReadOnlyList<string>> PurgeExpiredPartitionsAsync(
        string maintenanceConnectionString,
        AuditRetentionPolicy policy,
        AuditCategory partitionCategory,
        bool chainVerifiedGreen,
        AuditPurgeGuard.OpenIncident? openIncident,
        CancellationToken ct = default)
    {
        var purged = new List<string>();
        var now = DateTimeOffset.UtcNow;
        var monthStart = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);

        // Las particiones vivas son [now - MonthsAhead .. now + MonthsAhead]; se
        // evalúan las anteriores al mes actual (candidatas a vencimiento).
        for (var offset = -36; offset < 0; offset++)
        {
            var candidate = monthStart.AddMonths(offset);
            if (!policy.IsPartitionExpired(partitionCategory, candidate, now))
            {
                continue;
            }

            var partitionName = $"audit_entries_{candidate.ToString("yyyy_MM", CultureInfo.InvariantCulture)}";
            var blockReason = AuditPurgeGuard.EvaluatePurgeBlock(
                chainVerifiedGreen,
                await IsCheckpointAnchoredAsync(partitionName, ct),
                openIncident);

            if (blockReason is not null)
            {
                LogPurgeBlocked(partitionName, blockReason);
                continue;
            }

            await using var connection = new NpgsqlConnection(maintenanceConnectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = string.Create(CultureInfo.InvariantCulture,
                $"ALTER TABLE cmp_audit.audit_entries DETACH PARTITION cmp_audit.{partitionName}");
            try
            {
                await command.ExecuteNonQueryAsync(ct);
                purged.Add(partitionName);
                LogPartitionPurged(partitionName, 0);
            }
            catch (PostgresException ex) when (ex.SqlState == "42P01")
            {
                // La partición no existe (mes sin registros): nada que purgar.
            }
        }

        return purged;
    }

    private async Task<bool> IsCheckpointAnchoredAsync(string partitionName, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM cmp_audit.chain_checkpoints WHERE partition_name = @partition";
        command.Parameters.AddWithValue("partition", partitionName);
        var result = await command.ExecuteScalarAsync(ct);
        return result is long count && count > 0;
    }
}
