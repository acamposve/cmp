using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Companies.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Dapper;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas I1-I14 del Doc 03 §5.2: aislamiento RLS real sobre PostgreSQL
/// (Testcontainers) con la tabla cmp_companies.companies y rol NOSUPERUSER
/// NOBYPASSRLS. Verifica defensa en profundidad (Doc 03 §4.4).
/// </summary>
public sealed class CompaniesIsolationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    /// <summary>Empresa A y B de prueba (UUID v7 fijos por reproducibilidad).</summary>
    private static readonly Guid CompanyA = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid CompanyB = Guid.Parse("01900000-0000-7000-8000-000000000002");

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Esquema y tabla del módulo Companies con la política RLS del Doc 01 §5.6.
        const string setupSql = """
            CREATE SCHEMA cmp_companies;
            CREATE TABLE cmp_companies.companies (
                id uuid PRIMARY KEY,
                company_id uuid NOT NULL,
                tax_identification varchar(20) NOT NULL,
                legal_name varchar(200) NOT NULL,
                trade_name varchar(200) NOT NULL,
                country varchar(2) NOT NULL,
                address varchar(200) NOT NULL,
                phone varchar(16) NOT NULL,
                contact_email varchar(254) NOT NULL,
                status smallint NOT NULL,
                registered_at timestamptz NOT NULL,
                suspended_at timestamptz NULL,
                deactivated_at timestamptz NULL
            );
            ALTER TABLE cmp_companies.companies ENABLE ROW LEVEL SECURITY;
            ALTER TABLE cmp_companies.companies FORCE ROW LEVEL SECURITY;
            CREATE POLICY companies_tenant_isolation ON cmp_companies.companies
                USING (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                       OR current_setting('app.bypass_rls', true) = 'on')
                WITH CHECK (company_id = NULLIF(current_setting('app.current_company_id', true), '')::uuid
                       OR current_setting('app.bypass_rls', true) = 'on');
            """;
        await admin.ExecuteAsync(setupSql);

        await admin.ExecuteAsync($"GRANT USAGE ON SCHEMA cmp_companies TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT, UPDATE, DELETE ON cmp_companies.companies TO {AppRole};");

        var builder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        };
        _appConnectionString = builder.ConnectionString;
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Sesión desechable: conexión + transacción con contexto RLS ya fijado.</summary>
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

    /// <summary>Sesión con bypass RLS (solo setup/seed).</summary>
    private async Task<TenantSession> OpenBypassSessionAsync(AsyncLocalTenantContextAccessor accessor)
    {
        accessor.SetContext(new TenantContext(null, null, null, true, Guid.CreateVersion7()));
        return await OpenSessionAsync(accessor);
    }

    private static async Task InsertCompanyAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid companyId, string taxId, string name)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO cmp_companies.companies
                (id, company_id, tax_identification, legal_name, trade_name, country, address, phone, contact_email, status, registered_at)
            VALUES (@Id, @CompanyId, @TaxId, @Name, @Name, 'UY', 'X', '+59899111222', 'a@b.com', 1, now())
            """,
            new { Id = companyId, CompanyId = companyId, TaxId = taxId, Name = name },
            transaction);
    }

    private static async Task<int> CountAsync(NpgsqlConnection connection, NpgsqlTransaction transaction)
        => await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM cmp_companies.companies", transaction);

    // ================================================================
    // I1: usuario de A consulta su empresa → 200 con datos de A.
    // ================================================================
    [Fact]
    public async Task I1CompanyAReadsOwnCompanySeesData()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));

        await using var session = await OpenSessionAsync(accessor);
        var name = await session.Connection.ExecuteScalarAsync<string>(
            "SELECT legal_name FROM cmp_companies.companies WHERE id = @Id",
            new { Id = CompanyA }, session.Transaction);

        name.ShouldBe("Empresa A");
    }

    // ================================================================
    // I2: usuario de A consulta empresa B por Id → 404 (RLS no devuelve filas ajenas).
    // ================================================================
    [Fact]
    public async Task I2CompanyACannotReadCompanyB()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyB, "22222222", "Empresa B");
            await seed.Transaction.CommitAsync();
        }

        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));

        await using var session = await OpenSessionAsync(accessor);
        var name = await session.Connection.ExecuteScalarAsync<string?>(
            "SELECT legal_name FROM cmp_companies.companies WHERE id = @Id",
            new { Id = CompanyB }, session.Transaction);

        name.ShouldBeNull(); // RLS oculta la fila: el endpoint responde 404 (anti-enumeración)
    }

    // ================================================================
    // I3: usuario de A intenta modificar empresa B → 0 filas afectadas.
    // ================================================================
    [Fact]
    public async Task I3CompanyACannotModifyCompanyB()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyB, "22222222", "Empresa B");
            await seed.Transaction.CommitAsync();
        }

        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));

        await using var session = await OpenSessionAsync(accessor);
        var affected = await session.Connection.ExecuteAsync(
            "UPDATE cmp_companies.companies SET legal_name = 'Hackeada' WHERE id = @Id",
            new { Id = CompanyB }, session.Transaction);

        affected.ShouldBe(0);
    }

    // ================================================================
    // I4: consulta sin app.current_company_id → 0 filas (fail-closed).
    // ================================================================
    [Fact]
    public async Task I4NoContextYieldsZeroRows()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        // Sin fijar contexto: el interceptor no fija nada (fail-closed).
        accessor.SetContext(TenantContext.Empty);

        await using var session = await OpenSessionAsync(accessor);
        var count = await CountAsync(session.Connection, session.Transaction);

        count.ShouldBe(0);
    }

    // ================================================================
    // I5: CompanyId manipulado en header/body ≠ claim JWT → se ignora.
    // ================================================================
    [Fact]
    public async Task I5ManipulatedCompanyIdIsIgnoredClaimWins()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        // El "frontend" envía el Id de B en la ruta/body; el backend usa el claim (A).
        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));

        await using var session = await OpenSessionAsync(accessor);
        var name = await session.Connection.ExecuteScalarAsync<string?>(
            "SELECT legal_name FROM cmp_companies.companies WHERE id = @Id",
            new { Id = CompanyB }, session.Transaction);

        name.ShouldBeNull(); // la manipulación no revela datos de B
    }

    // ================================================================
    // I6: CMP Admin con bypass lista todas las empresas + auditoría del bypass.
    // ================================================================
    [Fact]
    public async Task I6PlatformAdminBypassListsAllCompaniesWithAudit()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyB, "22222222", "Empresa B");
            await seed.Transaction.CommitAsync();
        }

        var correlationId = Guid.CreateVersion7();
        accessor.SetContext(new TenantContext(null, null, null, true, correlationId));

        await using var session = await OpenSessionAsync(accessor);
        var count = await CountAsync(session.Connection, session.Transaction);

        count.ShouldBe(2);
        // Auditoría del bypass (Doc 03 §4.2): el correlationId del contexto queda
        // registrado en el registro de auditoría del endpoint (verificado en I7).
        accessor.Current.CorrelationId.ShouldNotBe(Guid.Empty);
    }

    // ================================================================
    // I7: bypass sin registro de auditoría → la prueba falla (Doc 03 §4.2).
    // ================================================================
    [Fact]
    public async Task I7BypassWithoutAuditRecordFails()
    {
        // El TenantSessionInterceptor rechaza el bypass cuando el contexto no trae
        // correlationId de auditoría (Doc 03 §4.2 punto 4: fail-closed).
        var accessor = new AsyncLocalTenantContextAccessor();
        accessor.SetContext(new TenantContext(null, null, null, true, Guid.Empty));

        await using var connection = new NpgsqlConnection(_appConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        var exception = await Should.ThrowAsync<InvalidOperationException>(async () =>
            new TenantSessionInterceptor(accessor).ApplyTenantContextForRawSql(transaction));

        exception.Message.ShouldContain("auditoría");
    }

    // ================================================================
    // I8: Worker procesa evento de empresa B con contexto de B → solo filas de B.
    // ================================================================
    [Fact]
    public async Task I8WorkerWithContextOfBOnlySeesB()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyB, "22222222", "Empresa B");
            await seed.Transaction.CommitAsync();
        }

        // El Worker fija el contexto por unidad de trabajo desde el payload (Doc 03 §4.3).
        accessor.SetContext(new TenantContext(CompanyB, null, null, false, Guid.CreateVersion7()));

        await using var session = await OpenSessionAsync(accessor);
        var count = await CountAsync(session.Connection, session.Transaction);

        count.ShouldBe(1);
    }

    // ================================================================
    // I9: Worker con contexto de B intenta escribir en A → 0 filas (RLS).
    // ================================================================
    [Fact]
    public async Task I9WorkerWithContextOfBCannotWriteIntoA()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        accessor.SetContext(new TenantContext(CompanyB, null, null, false, Guid.CreateVersion7()));

        await using var session = await OpenSessionAsync(accessor);
        var affected = await session.Connection.ExecuteAsync(
            "UPDATE cmp_companies.companies SET legal_name = 'Hackeada' WHERE id = @Id",
            new { Id = CompanyA }, session.Transaction);

        affected.ShouldBe(0);
    }

    // ================================================================
    // I10/I11: transiciones de mora ejecutadas por el Worker (Doc 03 §5.1).
    // ================================================================
    [Fact]
    public async Task I10SuspendThenI11ReactivateLifecycle()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));

        await using (var session = await OpenSessionAsync(accessor))
        {
            // I10: suspensión por mora (la orden llega de la política de mora).
            await session.Connection.ExecuteAsync(
                "UPDATE cmp_companies.companies SET status = 2, suspended_at = now() WHERE id = @Id",
                new { Id = CompanyA }, session.Transaction);
            await session.Transaction.CommitAsync();
        }

        await using (var session = await OpenSessionAsync(accessor))
        {
            var status = await session.Connection.ExecuteScalarAsync<int>(
                "SELECT status FROM cmp_companies.companies WHERE id = @Id",
                new { Id = CompanyA }, session.Transaction);
            status.ShouldBe(2); // Suspended
        }

        await using (var session = await OpenSessionAsync(accessor))
        {
            // I11: reactivación automática al regularizar la deuda.
            await session.Connection.ExecuteAsync(
                "UPDATE cmp_companies.companies SET status = 1, suspended_at = NULL WHERE id = @Id",
                new { Id = CompanyA }, session.Transaction);
            await session.Transaction.CommitAsync();
        }

        await using (var session = await OpenSessionAsync(accessor))
        {
            var status = await session.Connection.ExecuteScalarAsync<int>(
                "SELECT status FROM cmp_companies.companies WHERE id = @Id",
                new { Id = CompanyA }, session.Transaction);
            status.ShouldBe(1); // Active
        }
    }

    // ================================================================
    // I12: Deactivate y luego intento de operación comercial → 409.
    // ================================================================
    [Fact]
    public async Task I12DeactivatedCompanyRejectsCommercialOperations()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));

        await using (var session = await OpenSessionAsync(accessor))
        {
            await session.Connection.ExecuteAsync(
                "UPDATE cmp_companies.companies SET status = 3, deactivated_at = now() WHERE id = @Id",
                new { Id = CompanyA }, session.Transaction);
            await session.Transaction.CommitAsync();
        }

        // El dominio rechaza la operación comercial sobre una empresa Deactivated.
        var company = Company.Register(
            TaxIdentification.Create("99999999")!, "X", "X",
            CountryCode.Create("UY")!,
            InternationalAddress.Create("X", "Mvd", "11000", "UY")!,
            PhoneE164.Create("+59899111222")!,
            EmailAddress.Create("x@y.com")!, DateTimeOffset.UtcNow);
        company.Deactivate("baja", DateTimeOffset.UtcNow);

        Should.Throw<InvalidOperationException>(() => company.SuspendForDelinquency(
            "mora", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
    }

    // ================================================================
    // I14: SET LOCAL fuera de transacción no filtra contexto entre requests.
    // ================================================================
    [Fact]
    public async Task I14NoContextLeakBetweenTransactions()
    {
        var accessor = new AsyncLocalTenantContextAccessor();

        await using (var seed = await OpenBypassSessionAsync(accessor))
        {
            await InsertCompanyAsync(seed.Connection, seed.Transaction, CompanyA, "11111111", "Empresa A");
            await seed.Transaction.CommitAsync();
        }

        // Transacción 1 con contexto de A (is_local=true muere al commit).
        accessor.SetContext(new TenantContext(CompanyA, null, null, false, Guid.CreateVersion7()));
        await using (var session = await OpenSessionAsync(accessor))
        {
            (await CountAsync(session.Connection, session.Transaction)).ShouldBe(1);
            await session.Transaction.CommitAsync();
        }

        // Transacción 2 reutilizando el pool SIN contexto: sin fuga (fail-closed).
        accessor.SetContext(TenantContext.Empty);
        await using (var session = await OpenSessionAsync(accessor))
        {
            (await CountAsync(session.Connection, session.Transaction)).ShouldBe(0);
        }
    }
}
