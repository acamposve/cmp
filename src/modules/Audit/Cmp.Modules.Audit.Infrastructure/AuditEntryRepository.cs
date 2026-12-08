using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.Domain;
using Cmp.Modules.Audit.PublicApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// Escritor append-only de entradas de auditoría (Doc 11 §2.4): toma
/// pg_advisory_xact_lock sobre la clave fija del módulo, lee la cabeza de cadena
/// DENTRO del lock, asigna sequence_number estrictamente consecutivo, calcula el
/// EntryHash en la aplicación y actualiza la cabeza en la misma transacción.
/// Usa NpgsqlDataSource (no el DbContext): cada escritor concurrente necesita su
/// propia conexión física para el advisory lock (Doc 11 §2.4 regla 1).
/// </summary>
public sealed partial class AuditEntryWriter(
    NpgsqlDataSource dataSource,
    TimeProvider clock,
    ILogger<AuditEntryWriter> logger) : IAuditEntryWriter
{
    /// <summary>Clave fija del advisory lock del módulo Audit (Doc 11 §2.4).</summary>
    public const int AdvisoryLockKey = 190887430; // hashtext('cmp_audit.audit_entries')

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Audit append-only violation blocked by PostgreSQL.")]
    private static partial void LogAppendOnlyViolation(ILogger logger, PostgresException ex);

    public async Task<Guid> AppendAsync(AuditEntry entry, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        try
        {
            // 1. Lock serializado ligero: solo un escritor a la vez calcula
            //    previous_hash y asigna sequence_number (Doc 11 §2.4 regla 1).
            await using (var lockCommand = connection.CreateCommand())
            {
                lockCommand.Transaction = transaction;
                lockCommand.CommandText = "SELECT pg_advisory_xact_lock($1)";
                lockCommand.Parameters.AddWithValue(AdvisoryLockKey);
                await lockCommand.ExecuteNonQueryAsync(ct);
            }

            // 2. Cabeza de cadena leída DENTRO del lock (Doc 11 §2.4 regla 4):
            //    nunca un valor cacheado fuera de la transacción.
            long nextSequence;
            string previousHash;
            await using (var headCommand = connection.CreateCommand())
            {
                headCommand.Transaction = transaction;
                headCommand.CommandText = """
                    SELECT last_sequence, last_entry_hash
                    FROM cmp_audit.audit_chain_heads WHERE id = 1
                    FOR UPDATE
                    """;
                await using var reader = await headCommand.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                {
                    throw new InvalidOperationException(
                        "cmp_audit.audit_chain_heads no tiene la fila de cabeza (id = 1).");
                }

                nextSequence = await reader.GetFieldValueAsync<long>(0, ct) + 1;
                previousHash = await reader.GetFieldValueAsync<string>(1, ct);
            }

            // 3. Encadenamiento calculado en la aplicación (Doc 11 §2.3).
            var chained = entry.Chain(nextSequence, previousHash, clock);

            // 4. INSERT append-only + actualización de la cabeza en la misma tx.
            await using (var insertCommand = connection.CreateCommand())
            {
                insertCommand.Transaction = transaction;
                insertCommand.CommandText = """
                    INSERT INTO cmp_audit.audit_entries (
                        id, sequence_number, occurred_at, category, actor_type, actor_id,
                        company_id, operation, entity, entity_id, before_state, after_state,
                        origin_ip, origin_user_agent, origin_host, correlation_id,
                        previous_hash, entry_hash)
                    VALUES (
                        @id, @sequence, @occurred_at, @category, @actor_type, @actor_id,
                        @company_id, @operation, @entity, @entity_id,
                        @before_state::jsonb, @after_state::jsonb,
                        @origin_ip, @origin_user_agent, @origin_host, @correlation_id,
                        @previous_hash, @entry_hash);

                    UPDATE cmp_audit.audit_chain_heads
                    SET last_sequence = @sequence, last_entry_hash = @entry_hash, updated_at = now()
                    WHERE id = 1;
                    """;

                insertCommand.Parameters.AddWithValue("id", chained.Id.Value);
                insertCommand.Parameters.AddWithValue("sequence", chained.SequenceNumber);
                insertCommand.Parameters.AddWithValue("occurred_at", chained.OccurredAt);
                insertCommand.Parameters.AddWithValue("category", chained.Category.ToString());
                insertCommand.Parameters.AddWithValue("actor_type", chained.ActorType.ToString());
                insertCommand.Parameters.AddWithValue("actor_id", chained.ActorId);
                insertCommand.Parameters.AddWithValue("company_id",
                    chained.CompanyId.HasValue ? chained.CompanyId.Value : DBNull.Value);
                insertCommand.Parameters.AddWithValue("operation", chained.Operation);
                insertCommand.Parameters.AddWithValue("entity", chained.Entity);
                insertCommand.Parameters.AddWithValue("entity_id", chained.EntityId);
                insertCommand.Parameters.AddWithValue("before_state",
                    chained.BeforeState is null ? DBNull.Value : chained.BeforeState.RootElement.ToString());
                insertCommand.Parameters.AddWithValue("after_state",
                    chained.AfterState is null ? DBNull.Value : chained.AfterState.RootElement.ToString());
                insertCommand.Parameters.AddWithValue("origin_ip",
                    chained.Origin.IpAddress is null ? DBNull.Value : (object)chained.Origin.IpAddress);
                insertCommand.Parameters.AddWithValue("origin_user_agent",
                    chained.Origin.UserAgent is null ? DBNull.Value : (object)chained.Origin.UserAgent);
                insertCommand.Parameters.AddWithValue("origin_host", chained.Origin.Host);
                insertCommand.Parameters.AddWithValue("correlation_id",
                    chained.CorrelationId is null ? DBNull.Value : (object)chained.CorrelationId);
                insertCommand.Parameters.AddWithValue("previous_hash", chained.PreviousHash);
                insertCommand.Parameters.AddWithValue("entry_hash", chained.EntryHash);

                await insertCommand.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return chained.Id.Value;
        }
        catch (PostgresException ex) when (ex.SqlState == "42501")
        {
            await transaction.RollbackAsync(ct);
            LogAppendOnlyViolation(logger, ex);
            throw;
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }
}

/// <summary>
/// Lector de solo lectura de entradas de auditoría (Doc 11 §6.1): consulta
/// paginada con filtros y ventana mensual para la verificación de la cadena.
/// </summary>
public sealed class AuditEntryReader(AuditDbContext dbContext) : IAuditEntryReader
{
    public async Task<(IReadOnlyList<AuditEntryDto> Items, long Total)> QueryAsync(
        AuditQueryFilter filter, CancellationToken ct = default)
    {
        var query = dbContext.Entries.AsNoTracking();

        if (filter.CompanyId.HasValue)
        {
            query = query.Where(e => e.CompanyId == filter.CompanyId);
        }

        if (filter.Category.HasValue)
        {
            query = query.Where(e => e.Category == Map(filter.Category.Value));
        }

        if (filter.ActorId.HasValue)
        {
            query = query.Where(e => e.ActorId == filter.ActorId.Value);
        }

        if (!string.IsNullOrEmpty(filter.Entity))
        {
            query = query.Where(e => e.Entity == filter.Entity);
        }

        if (filter.EntityId.HasValue)
        {
            query = query.Where(e => e.EntityId == filter.EntityId.Value);
        }

        if (filter.FromUtc.HasValue)
        {
            query = query.Where(e => e.OccurredAt >= filter.FromUtc.Value);
        }

        if (filter.ToUtc.HasValue)
        {
            query = query.Where(e => e.OccurredAt <= filter.ToUtc.Value);
        }

        var total = await query.LongCountAsync(ct);
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 500);

        var items = await query
            .OrderBy(e => e.SequenceNumber)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items.Select(MapToDto).ToList(), total);
    }

    public async Task<IReadOnlyList<AuditEntryDto>> GetByMonthRangeAsync(
        DateOnly fromMonth, DateOnly toMonth, CancellationToken ct = default)
    {
        var from = new DateTimeOffset(fromMonth.Year, fromMonth.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var toMonthStart = new DateTimeOffset(toMonth.Year, toMonth.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var to = toMonthStart.AddMonths(1);

        // La verificación de la cadena es una operación de plataforma (Doc 11 §4.3:
        // corre en el Worker con rol propio y debe ver TODA la cadena, incluidos
        // bloques globales sin company_id). Se ejecuta en transacción explícita con
        // bypass RLS local (auditable a nivel de sesión, Doc 03 §4.3).
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        await dbContext.Database.ExecuteSqlRawAsync(
            "SELECT set_config('app.bypass_rls', 'on', true)", ct);

        var items = await dbContext.Entries.AsNoTracking()
            .Where(e => e.OccurredAt >= from && e.OccurredAt < to)
            .OrderBy(e => e.SequenceNumber)
            .ToListAsync(ct);

        await transaction.CommitAsync(ct);
        return items.Select(MapToDto).ToList();
    }

    private static AuditEntryDto MapToDto(AuditEntry entry) => new(
        entry.Id.Value,
        entry.SequenceNumber,
        entry.OccurredAt,
        Map(entry.Category),
        Map(entry.ActorType),
        entry.ActorId,
        entry.CompanyId,
        entry.Operation,
        entry.Entity,
        entry.EntityId,
        entry.BeforeState,
        entry.AfterState,
        entry.Origin.IpAddress,
        entry.Origin.UserAgent,
        entry.Origin.Host,
        entry.CorrelationId,
        entry.PreviousHash,
        entry.EntryHash);

    private static AuditCategory Map(AuditCategoryDto category) => category switch
    {
        AuditCategoryDto.Identity => AuditCategory.Identity,
        AuditCategoryDto.Users => AuditCategory.Users,
        AuditCategoryDto.Authorization => AuditCategory.Authorization,
        AuditCategoryDto.Commercial => AuditCategory.Commercial,
        AuditCategoryDto.Billing => AuditCategory.Billing,
        AuditCategoryDto.Licenses => AuditCategory.Licenses,
        AuditCategoryDto.Security => AuditCategory.Security,
        _ => AuditCategory.System,
    };

    private static AuditCategoryDto Map(AuditCategory category) => category switch
    {
        AuditCategory.Identity => AuditCategoryDto.Identity,
        AuditCategory.Users => AuditCategoryDto.Users,
        AuditCategory.Authorization => AuditCategoryDto.Authorization,
        AuditCategory.Commercial => AuditCategoryDto.Commercial,
        AuditCategory.Billing => AuditCategoryDto.Billing,
        AuditCategory.Licenses => AuditCategoryDto.Licenses,
        AuditCategory.Security => AuditCategoryDto.Security,
        _ => AuditCategoryDto.System,
    };

    private static AuditActorType Map(AuditActorTypeDto actorType) => actorType switch
    {
        AuditActorTypeDto.User => AuditActorType.User,
        AuditActorTypeDto.Process => AuditActorType.Process,
        _ => AuditActorType.System,
    };

    private static AuditActorTypeDto Map(AuditActorType actorType) => actorType switch
    {
        AuditActorType.User => AuditActorTypeDto.User,
        AuditActorType.Process => AuditActorTypeDto.Process,
        _ => AuditActorTypeDto.System,
    };
}
