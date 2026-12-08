using Cmp.BuildingBlocks.Application;
using Npgsql;
using NpgsqlTypes;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Fábrica de conexiones para Dapper/SQL crudo (Doc 01 §5.7). Garantiza que toda
/// conexión transaccional reciba las variables set_config(..., true) antes de
/// ejecutar consultas: nunca se abre una conexión sin contexto.
/// </summary>
public interface ITenantDbConnectionFactory
{
    /// <summary>
    /// Abre una conexión y fija el contexto multi-tenant dentro de una transacción
    /// explícita. El invocador es responsable de hacer commit/rollback y de desechar
    /// la transacción y la conexión.
    /// </summary>
    Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> OpenWithTenantContextAsync(
        CancellationToken cancellationToken = default);
}

public sealed class TenantDbConnectionFactory(string connectionString, ITenantContextAccessor tenantAccessor)
    : ITenantDbConnectionFactory
{
    private readonly string _connectionString = connectionString;
    private readonly ITenantContextAccessor _tenantAccessor = tenantAccessor;

    public async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> OpenWithTenantContextAsync(
        CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var interceptor = new TenantSessionInterceptor(_tenantAccessor);
        interceptor.ApplyTenantContextForRawSql(transaction);

        return (connection, transaction);
    }
}
