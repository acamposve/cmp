using System.Data.Common;
using Cmp.BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Fija el contexto multi-tenant en cada transacción vía set_config(..., is_local => true)
/// (Doc 01 §5.4). Es un DbTransactionInterceptor —no de conexión— porque SET LOCAL solo
/// surte efecto dentro de un bloque transaccional activo: el contexto muere con el
/// commit/rollback (is_local=true) y no hay fuga entre requests que reutilizan conexiones del pool.
/// </summary>
public sealed class TenantSessionInterceptor(ITenantContextAccessor tenantAccessor) : DbTransactionInterceptor, ISaveChangesInterceptor, IDbCommandInterceptor
{
    private readonly ITenantContextAccessor _tenantAccessor = tenantAccessor;

    // ==== Consultas (lecturas) ====
    // Las consultas de EF no abren transacción: TransactionStarted no se dispara y el
    // set_config is_local nunca sería visible. Para lecturas se aplica el contexto a
    // nivel de SESIÓN (is_local=false) antes del comando y se restablece después, de
    // modo que el RLS filtre correctamente sin fugas entre conexiones del pool
    // (Npgsql ejecuta RESET ALL al devolver la conexión al pool).

    public InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        ApplySessionContext(command);
        return result;
    }

    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        await ApplySessionContextAsync(command, cancellationToken);
        return result;
    }

    public InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        ApplySessionContext(command);
        return result;
    }

    public async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        await ApplySessionContextAsync(command, cancellationToken);
        return result;
    }

    public DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        => result;

    public ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult(result);

    public object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
        => result;

    public ValueTask<object?> ScalarExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, object? result,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult(result);

    public void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        // El reset de sesión lo realiza Npgsql (DISCARD ALL) al devolver la conexión al pool.
    }

    public Task CommandFailedAsync(
        DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    private void ApplySessionContext(DbCommand command)
    {
        if (IsOwnConfigCommand(command) || eventDataHasTransaction(command))
        {
            return;
        }

        var tenant = _tenantAccessor.Current;
        if (tenant.IsPlatformAdmin)
        {
            ExecuteSession(command, "SELECT set_config('app.bypass_rls', 'on', false)");
            return;
        }

        if (tenant.CompanyId is { } companyId)
        {
            ExecuteSession(command,
                "SELECT set_config('app.current_company_id', @id::text, false)",
                new NpgsqlParameter("@id", NpgsqlDbType.Uuid) { Value = companyId });
        }

        // W4-T1 (Doc 13 §2.2): el titular autenticado fija también su UserId para las
        // políticas RLS de datos personales (cmp_privacy: user_id = app.current_user_id).
        if (tenant.UserId is { } userId)
        {
            ExecuteSession(command,
                "SELECT set_config('app.current_user_id', @uid::text, false)",
                new NpgsqlParameter("@uid", NpgsqlDbType.Uuid) { Value = userId });
        }
    }

    private async Task ApplySessionContextAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (IsOwnConfigCommand(command) || eventDataHasTransaction(command))
        {
            return;
        }

        var tenant = _tenantAccessor.Current;
        if (tenant.IsPlatformAdmin)
        {
            await ExecuteSessionAsync(command, "SELECT set_config('app.bypass_rls', 'on', false)", null, cancellationToken);
            return;
        }

        if (tenant.CompanyId is { } companyId)
        {
            await ExecuteSessionAsync(command,
                "SELECT set_config('app.current_company_id', @id::text, false)",
                new NpgsqlParameter("@id", NpgsqlDbType.Uuid) { Value = companyId },
                cancellationToken);
        }

        // W4-T1 (Doc 13 §2.2): UserId del titular para RLS de datos personales.
        if (tenant.UserId is { } userId)
        {
            await ExecuteSessionAsync(command,
                "SELECT set_config('app.current_user_id', @uid::text, false)",
                new NpgsqlParameter("@uid", NpgsqlDbType.Uuid) { Value = userId },
                cancellationToken);
        }
    }


    private void ResetSessionContext(DbCommand command)
    {
        if (IsOwnConfigCommand(command) || eventDataHasTransaction(command))
        {
            return;
        }

        var tenant = _tenantAccessor.Current;
        if (tenant.IsPlatformAdmin || tenant.CompanyId is not null)
        {
            ExecuteSession(command,
                "SELECT set_config('app.current_company_id', '', false), set_config('app.bypass_rls', '', false)");
        }
    }

    private async Task ResetSessionContextAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (IsOwnConfigCommand(command) || eventDataHasTransaction(command))
        {
            return;
        }

        var tenant = _tenantAccessor.Current;
        if (tenant.IsPlatformAdmin || tenant.CompanyId is not null)
        {
            await ExecuteSessionAsync(command,
                "SELECT set_config('app.current_company_id', '', false), set_config('app.bypass_rls', '', false)",
                null,
                cancellationToken);
        }
    }

    private static bool IsOwnConfigCommand(DbCommand command)
        => command.CommandText.Contains("set_config", StringComparison.OrdinalIgnoreCase);

    private static bool eventDataHasTransaction(DbCommand command)
        => command.Transaction is not null;

    private static void ExecuteSession(DbCommand command, string sql, NpgsqlParameter? parameter = null)
    {
        using var sessionCommand = command.Connection!.CreateCommand();
        sessionCommand.CommandText = sql;
        if (parameter is not null)
        {
            sessionCommand.Parameters.Add(parameter);
        }

        sessionCommand.ExecuteNonQuery();
    }

    private static async Task ExecuteSessionAsync(
        DbCommand command, string sql, NpgsqlParameter? parameter, CancellationToken cancellationToken)
    {
        await using var sessionCommand = command.Connection!.CreateCommand();
        sessionCommand.CommandText = sql;
        if (parameter is not null)
        {
            sessionCommand.Parameters.Add(parameter);
        }

        await sessionCommand.ExecuteNonQueryAsync(cancellationToken);
    }

    public override DbTransaction TransactionStarted(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result)
    {
        ApplyTenantContext(result);
        return result;
    }

    /// <summary>
    /// SaveChanges con autocommit (sin transacción explícita): EF no dispara
    /// TransactionStarted, así que se abre una transacción aquí para que el
    /// set_config is_local del contexto de tenant sea visible para el INSERT.
    /// Solo se commitea la transacción abierta por el propio interceptor: las
    /// transacciones explícitas del llamador se respetan (no doble commit).
    /// </summary>
    public InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context && context.Database.CurrentTransaction is null)
        {
            context.Database.BeginTransaction();
            _ownedTransactions.TryAdd(context, 0);
        }

        return result;
    }

    public async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context && context.Database.CurrentTransaction is null)
        {
            await context.Database.BeginTransactionAsync(cancellationToken);
            _ownedTransactions.TryAdd(context, 0);
        }

        return result;
    }

    /// <summary>Contextos cuya transacción fue abierta por el propio interceptor.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<DbContext, byte> _ownedTransactions = new();

    /// <summary>Commit de la transacción abierta en SavingChanges (autocommit).</summary>
    // CA1822: los métodos de ISaveChangesInterceptor no pueden ser static (interfaz).
#pragma warning disable CA1822
    public void SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (eventData.Context is { } context && _ownedTransactions.TryRemove(context, out _) && context.Database.CurrentTransaction is { } transaction)
        {
            transaction.Commit();
        }
    }

    public async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context && _ownedTransactions.TryRemove(context, out _) && context.Database.CurrentTransaction is { } transaction)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return result;
    }
#pragma warning restore CA1822

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        ApplyTenantContext(result);
        return ValueTask.FromResult(result);
    }

    private void ApplyTenantContext(DbTransaction transaction)
        => ApplyTenantContextForRawSql(transaction);

    /// <summary>Punto de entrada reutilizable por <see cref="TenantDbConnectionFactory"/> y las pruebas de integración.</summary>
    public void ApplyTenantContextForRawSql(DbTransaction transaction)
    {
        var tenant = _tenantAccessor.Current;

        if (tenant.IsPlatformAdmin)
        {
            if (tenant.CorrelationId == Guid.Empty)
            {
                // Bypass sin marca de auditoría posible: fail-closed (Doc 03 §4.2 punto 4:
                // "un bypass sin registro de auditoría asociado hace fallar la prueba").
                throw new InvalidOperationException(
                    "Bypass RLS sin correlationId de auditoría: transacción rechazada (Doc 03 §4.2).");
            }

            // CMP Admin: bypass explícito, siempre auditado (constitution §14, Doc 03 §4.2).
            // is_local = true: el valor muere con la transacción.
            Execute(transaction, "SELECT set_config('app.bypass_rls', 'on', true)");
            return;
        }

        if (tenant.CompanyId is { } companyId)
        {
            // Consulta parametrizada: sin interpolación de strings (previene inyección SQL).
            // set_config espera text: el UUID se envía como texto (PostgreSQL lo castea en el USING).
            Execute(transaction,
                "SELECT set_config('app.current_company_id', @id::text, true)",
                new NpgsqlParameter("@id", NpgsqlDbType.Uuid) { Value = companyId });
        }
        else
        {
            // Sin contexto de empresa: RLS bloquea todo acceso multi-tenant por defecto (fail-closed).
            Execute(transaction,
                "SELECT set_config('app.current_company_id', @id::text, true)",
                new NpgsqlParameter("@id", NpgsqlDbType.Uuid) { Value = Guid.Empty });
        }

        // W4-T1 (Doc 13 §2.2): UserId del titular para las políticas RLS de datos
        // personales (cmp_privacy: user_id = app.current_user_id). is_local = true.
        if (tenant.UserId is { } userId)
        {
            Execute(transaction,
                "SELECT set_config('app.current_user_id', @uid::text, true)",
                new NpgsqlParameter("@uid", NpgsqlDbType.Uuid) { Value = userId });
        }
    }

    private static void Execute(DbTransaction transaction, string command, params NpgsqlParameter[] parameters)
    {
        using var dbCommand = transaction.Connection!.CreateCommand();
        dbCommand.Transaction = transaction;
        dbCommand.CommandText = command;
        dbCommand.Parameters.AddRange(parameters);
        dbCommand.ExecuteNonQuery();
    }
}
