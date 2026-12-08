using System.Globalization;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// Gestor de particiones mensuales (Doc 11 §2.2): crea con antelación las
/// particiones del mes actual y los 3 siguientes. Invocado por Cmp.Worker en
/// cada arranque. La purga por retención usa DETACH PARTITION (jamás DELETE).
/// </summary>
public sealed partial class AuditPartitionManager(NpgsqlDataSource dataSource, ILogger<AuditPartitionManager> logger)
{
    /// <summary>Meses de antelación con los que se crean particiones (Doc 11 §2.2).</summary>
    public const int MonthsAhead = 3;

    [LoggerMessage(Level = LogLevel.Debug,
        Message = "Audit partition {Partition} ensured.")]
    private static partial void LogPartitionEnsured(ILogger logger, string partition);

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
}
