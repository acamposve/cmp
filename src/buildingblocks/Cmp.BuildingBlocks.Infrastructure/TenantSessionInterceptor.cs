using System.Data.Common;
using Cmp.BuildingBlocks.Application;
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
public sealed class TenantSessionInterceptor(ITenantContextAccessor tenantAccessor) : DbTransactionInterceptor
{
    private readonly ITenantContextAccessor _tenantAccessor = tenantAccessor;

    public override DbTransaction TransactionStarted(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result)
    {
        ApplyTenantContext(result);
        return result;
    }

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
