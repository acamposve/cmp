using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Dapper;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas obligatorias de aislamiento multi-tenant (Doc 01 §5.8, Doc 03 §5.2) sobre
/// PostgreSQL real con Testcontainers. Verifica el TenantSessionInterceptor y la
/// política RLS exacta del Doc 01 §5.6. Conecta como rol NO superusuario: RLS solo
/// aplica a roles sin BYPASSRLS (el superusuario siempre lo evita).
/// </summary>
public sealed class TenantIsolationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        // Rol de aplicación sin BYPASSRLS ni superusuario: RLS le aplica siempre.
        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Tabla de prueba multi-tenant con la política RLS exacta del Doc 01 §5.6.
        const string setupSql = """
            CREATE SCHEMA cmp_test;
            CREATE TABLE cmp_test.tenant_rows (
                id uuid PRIMARY KEY,
                company_id uuid NOT NULL,
                label text NOT NULL
            );
            ALTER TABLE cmp_test.tenant_rows ENABLE ROW LEVEL SECURITY;
            ALTER TABLE cmp_test.tenant_rows FORCE ROW LEVEL SECURITY;
            CREATE POLICY tenant_isolation ON cmp_test.tenant_rows
                USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                       OR current_setting('app.bypass_rls', true) = 'on');
            """;
        await admin.ExecuteAsync(setupSql);
        await admin.ExecuteAsync($"GRANT USAGE ON SCHEMA cmp_test TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_test TO {AppRole};");

        var builder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        };
        _appConnectionString = builder.ConnectionString;
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Sesión desechable: conexión + transacción con contexto ya fijado por el interceptor.</summary>
    private sealed class TenantSession(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection { get; } = connection;
        public NpgsqlTransaction Transaction { get; } = transaction;

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    private async Task<TenantSession> OpenSessionAsync(AsyncLocalTenantContextAccessor accessor)
    {
        var connection = new NpgsqlConnection(_appConnectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        new TenantSessionInterceptor(accessor).ApplyTenantContextForRawSql(transaction);
        return new TenantSession(connection, transaction);
    }

    /// <summary>Sesión con bypass RLS (solo para sembrar datos de prueba).</summary>
    private async Task<TenantSession> OpenBypassSessionAsync(AsyncLocalTenantContextAccessor accessor)
    {
        accessor.SetContext(new TenantContext(null, null, null, true, Guid.CreateVersion7()));
        return await OpenSessionAsync(accessor);
    }

    private static async Task<int> CountRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction)
        => await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM cmp_test.tenant_rows", transaction);

    private static async Task InsertRowAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid companyId, string label)
    {
        await connection.ExecuteAsync(
            "INSERT INTO cmp_test.tenant_rows (id, company_id, label) VALUES (@Id, @CompanyId, @Label)",
            new { Id = Guid.CreateVersion7(), CompanyId = companyId, Label = label },
            transaction);
    }

    [Fact]
    public async Task CompanyACannotReadOrWriteCompanyBRows()
    {
        // Arrange: filas de A y B sembradas con bypass (setup).
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var session = await OpenBypassSessionAsync(accessor))
        {
            await InsertRowAsync(session.Connection, session.Transaction, companyA, "fila-A1");
            await InsertRowAsync(session.Connection, session.Transaction, companyB, "fila-B1");
            await session.Transaction.CommitAsync();
        }

        // Act: usuario de la empresa A (sin bypass).
        accessor.SetContext(new TenantContext(companyA, null, null, false, Guid.CreateVersion7()));

        await using (var session = await OpenSessionAsync(accessor))
        {
            // RLS: solo ve filas de A.
            var visibleCompanies = await session.Connection.QueryAsync<Guid>(
                "SELECT company_id FROM cmp_test.tenant_rows", transaction: session.Transaction);
            visibleCompanies.ShouldNotBeEmpty();
            visibleCompanies.All(c => c == companyA).ShouldBeTrue();

            // Escritura en B debe fallar por RLS: 42501 (new row violates row-level security).
            var ex = await Should.ThrowAsync<PostgresException>(async () =>
                await InsertRowAsync(session.Connection, session.Transaction, companyB, "intrusion"));

            ex.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [Fact]
    public async Task NoContextReturnsZeroRowsFailClosed()
    {
        // Arrange: filas de A sembradas con bypass.
        var companyA = Guid.CreateVersion7();
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var session = await OpenBypassSessionAsync(accessor))
        {
            await InsertRowAsync(session.Connection, session.Transaction, companyA, "fila-A1");
            await session.Transaction.CommitAsync();
        }

        // Act: sin contexto (fail-closed → Guid.Empty).
        accessor.Clear();

        await using (var session = await OpenSessionAsync(accessor))
        {
            var count = await CountRowsAsync(session.Connection, session.Transaction);

            count.ShouldBe(0);
        }
    }

    [Fact]
    public async Task PlatformAdminBypassRlsAccessesAllRows()
    {
        // Arrange: filas de A y B.
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var session = await OpenBypassSessionAsync(accessor))
        {
            await InsertRowAsync(session.Connection, session.Transaction, companyA, "fila-A1");
            await InsertRowAsync(session.Connection, session.Transaction, companyB, "fila-B1");
            await session.Transaction.CommitAsync();
        }

        // Act: plataforma admin (bypass RLS).
        accessor.SetContext(new TenantContext(null, null, null, true, Guid.CreateVersion7()));

        await using (var session = await OpenSessionAsync(accessor))
        {
            var count = await CountRowsAsync(session.Connection, session.Transaction);

            count.ShouldBe(2);
        }
    }

    [Fact]
    public async Task TransactionIsolationNoLeakAcrossPooledConnections()
    {
        // Arrange: filas de A y B.
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var session = await OpenBypassSessionAsync(accessor))
        {
            await InsertRowAsync(session.Connection, session.Transaction, companyA, "fila-A1");
            await InsertRowAsync(session.Connection, session.Transaction, companyB, "fila-B1");
            await session.Transaction.CommitAsync();
        }

        // Act 1: transacción con contexto de A (is_local=true muere al commit).
        accessor.SetContext(new TenantContext(companyA, null, null, false, Guid.CreateVersion7()));

        await using (var session = await OpenSessionAsync(accessor))
        {
            var count = await CountRowsAsync(session.Connection, session.Transaction);
            count.ShouldBe(1);
            await session.Transaction.CommitAsync();
        }

        // Act 2: nueva transacción SIN contexto sobre conexión nueva del pool.
        // Si set_config no fuera is_local, la variable seguiría fijada (fuga).
        accessor.Clear();

        await using (var session = await OpenSessionAsync(accessor))
        {
            var count = await CountRowsAsync(session.Connection, session.Transaction);

            count.ShouldBe(0);
        }
    }
}
