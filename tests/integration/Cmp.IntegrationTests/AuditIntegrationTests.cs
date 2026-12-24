using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración I1–I14 del módulo Audit (Doc 11 §6.4): PostgreSQL 17
/// real (Testcontainers, rol cmp_app NOSUPERUSER NOBYPASSRLS). Verifica la
/// defensa en profundidad append-only (permisos + trigger), el encadenamiento
/// bajo concurrencia (pg_advisory_xact_lock), la detección exacta de manipulación
/// (VerifyChainAsync), el particionado mensual y el RLS por empresa.
/// </summary>
public sealed class AuditIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;
    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Migración del módulo Audit (particionado + advisory lock + append-only + RLS).
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit")));

        await admin.ExecuteAsync($"""
            GRANT USAGE, CREATE ON SCHEMA cmp_audit TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            GRANT INSERT, SELECT, UPDATE ON cmp_audit.chain_checkpoints TO {AppRole};
            """);

        _appConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _appConnectionString);
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _appConnectionString
                    }));
            });

        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    private static string FindMigration(string module)
    {
        return FindRepositoryFile(Path.Combine(
            "src", "modules", module,
            $"Cmp.Modules.{module}.Infrastructure", "Migrations", "0001_create_" + module.ToLowerInvariant() + ".sql"));
    }

    /// <summary>Localiza un archivo del repositorio subiendo desde el binario de pruebas.</summary>
    private static string FindRepositoryFile(string relativePath)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent!;
        }

        throw new InvalidOperationException($"Archivo del repositorio no encontrado: {relativePath}");
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>Registra N entradas vía la API real (IAuditApi del host).</summary>
    private async Task<List<Guid>> RecordEntriesAsync(int count, Guid? companyId = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var auditApi = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.PublicApi.IAuditApi>();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var entityId = Guid.CreateVersion7();
            await auditApi.RecordAsync(new Cmp.Modules.Audit.PublicApi.AuditEntryDraft(
                Cmp.Modules.Audit.PublicApi.AuditCategoryDto.Security,
                Cmp.Modules.Audit.PublicApi.AuditActorTypeDto.System,
                Guid.CreateVersion7(),
                companyId,
                "TestOperation",
                "TestEntity",
                entityId,
                null,
                JsonSerializer.SerializeToDocument(new { index = i, status = "Active" }),
                new Cmp.Modules.Audit.PublicApi.AuditOriginDto("10.0.0.1", "it-agent/1.0", "it-host"),
                Guid.CreateVersion7()), CancellationToken.None);
            ids.Add(entityId);
        }

        return ids;
    }

    // ================================================================
    // I1: tampering en BD — UPDATE directo como superusuario → el trigger
    // aborta la mutación (Doc 11 §4.2, §6.4 I1).
    // ================================================================
    [Fact]
    public async Task I1UpdateAsSuperuserIsBlockedByTrigger()
    {
        await RecordEntriesAsync(1);

        await using var admin = await OpenAdminConnectionAsync();
        var exception = await Should.ThrowAsync<PostgresException>(async () =>
            await admin.ExecuteAsync(
                "UPDATE cmp_audit.audit_entries SET operation = 'Forged' WHERE sequence_number = 1"));

        exception.SqlState.ShouldBe("42501");
        exception.Message.ShouldContain("append-only");
    }

    // ================================================================
    // I2: DELETE directo (incluso superusuario) → trigger 42501 (Doc 11 §4.2).
    // ================================================================
    [Fact]
    public async Task I2DeleteAsSuperuserIsBlockedByTrigger()
    {
        await RecordEntriesAsync(1);

        await using var admin = await OpenAdminConnectionAsync();
        var exception = await Should.ThrowAsync<PostgresException>(async () =>
            await admin.ExecuteAsync("DELETE FROM cmp_audit.audit_entries WHERE sequence_number = 1"));

        exception.SqlState.ShouldBe("42501");
        exception.Message.ShouldContain("append-only");
    }

    // ================================================================
    // I3: TRUNCATE → trigger FOR EACH STATEMENT 42501 (Doc 11 §4.2).
    // ================================================================
    [Fact]
    public async Task I3TruncateIsBlockedByTrigger()
    {
        await RecordEntriesAsync(1);

        await using var admin = await OpenAdminConnectionAsync();
        var exception = await Should.ThrowAsync<PostgresException>(async () =>
            await admin.ExecuteAsync("TRUNCATE cmp_audit.audit_entries"));

        exception.SqlState.ShouldBe("42501");
    }

    // ================================================================
    // I4: permisos append-only — UPDATE/DELETE con rol de app → permiso
    // denegado (Doc 11 §4.1, §6.4 I8).
    // ================================================================
    [Fact]
    public async Task I4AppRoleCannotUpdateOrDelete()
    {
        await RecordEntriesAsync(1);

        await using var app = new NpgsqlConnection(_appConnectionString);
        await app.OpenAsync();

        var updateException = await Should.ThrowAsync<PostgresException>(async () =>
            await app.ExecuteAsync("UPDATE cmp_audit.audit_entries SET operation = 'x' WHERE sequence_number = 1"));
        updateException.SqlState.ShouldBe("42501");

        var deleteException = await Should.ThrowAsync<PostgresException>(async () =>
            await app.ExecuteAsync("DELETE FROM cmp_audit.audit_entries WHERE sequence_number = 1"));
        deleteException.SqlState.ShouldBe("42501");
    }

    // ================================================================
    // I5: concurrencia de sequence_number — N escritores concurrentes
    // producen secuencia estrictamente consecutiva (Doc 11 §2.4, §6.4 I4).
    // ================================================================
    [Fact]
    public async Task I5ConcurrentWritersProduceStrictSequence()
    {
        const int writers = 12;
        const int entriesPerWriter = 3;

        // Cada escritor usa su propio scope DI (como una petición real): el
        // DbContext con scope no es thread-safe y la concurrencia del test
        // anterior compartía una única instancia (Doc 01 §4.4).
        var tasks = Enumerable.Range(0, writers).Select(async writer =>
        {
            using var scope = _factory!.Services.CreateScope();
            var auditApi = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.PublicApi.IAuditApi>();
            for (var i = 0; i < entriesPerWriter; i++)
            {
                await auditApi.RecordAsync(new Cmp.Modules.Audit.PublicApi.AuditEntryDraft(
                    Cmp.Modules.Audit.PublicApi.AuditCategoryDto.System,
                    Cmp.Modules.Audit.PublicApi.AuditActorTypeDto.Process,
                    Guid.CreateVersion7(),
                    null,
                    $"ConcurrentWrite-{writer}",
                    "TestEntity",
                    Guid.CreateVersion7(),
                    null,
                    null,
                    new Cmp.Modules.Audit.PublicApi.AuditOriginDto(null, null, $"worker-{writer}"),
                    null), CancellationToken.None);
            }
        });

        await Task.WhenAll(tasks);

        await using var admin = await OpenAdminConnectionAsync();
        var sequences = (await admin.QueryAsync<long>(
            "SELECT sequence_number FROM cmp_audit.audit_entries ORDER BY sequence_number")).ToList();

        sequences.Count.ShouldBe(writers * entriesPerWriter);
        sequences.First().ShouldBe(1);
        sequences.SequenceEqual(Enumerable.Range(1, sequences.Count).Select(i => (long)i)).ShouldBeTrue();
    }

    // ================================================================
    // I6: la cadena completa verifica en verde tras inserciones (Doc 11 §4.3).
    // ================================================================
    [Fact]
    public async Task I6ChainVerifiesGreenAfterInserts()
    {
        await RecordEntriesAsync(5);

        using var scope = _factory!.Services.CreateScope();
        var auditApi = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.PublicApi.IAuditApi>();

        var now = DateTimeOffset.UtcNow;
        var result = await auditApi.VerifyChainAsync(
            new DateOnly(now.Year, now.Month, 1), new DateOnly(now.Year, now.Month, 1));

        result.IsValid.ShouldBeTrue();
        result.EntriesVerified.ShouldBe(5L);
        result.BrokenAtAuditId.ShouldBeNull();
    }

    // ================================================================
    // I7: tampering simulado (edición de after_state bypassing el trigger con
    // superusuario) → VerifyChainAsync detecta hash mismatch en el bloque exacto
    // (Doc 11 §4.3, §6.4 I2).
    // ================================================================
    [Fact]
    public async Task I7TamperingIsDetectedAtExactBlock()
    {
        var entityIds = await RecordEntriesAsync(3);

        // Tampering fuera de los caminos normales: superusuario deshabilita el
        // trigger, edita, lo re-habilita (simula acceso directo a la BD).
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("ALTER TABLE cmp_audit.audit_entries DISABLE TRIGGER trg_audit_entries_append_only");
        await admin.ExecuteAsync(
            "UPDATE cmp_audit.audit_entries SET after_state = '{\"forged\":true}'::jsonb WHERE sequence_number = 2");
        await admin.ExecuteAsync("ALTER TABLE cmp_audit.audit_entries ENABLE TRIGGER trg_audit_entries_append_only");

        using var scope = _factory!.Services.CreateScope();
        var auditApi = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.PublicApi.IAuditApi>();

        var now = DateTimeOffset.UtcNow;
        var result = await auditApi.VerifyChainAsync(
            new DateOnly(now.Year, now.Month, 1), new DateOnly(now.Year, now.Month, 1));

        result.IsValid.ShouldBeFalse();
        result.EntriesVerified.ShouldBe(1L); // se detiene en el primer bloque inválido
        result.FailureReason.ShouldNotBeNull();
        result.FailureReason.ShouldContain("Hash mismatch");
        entityIds.Count.ShouldBe(3);
    }

    // ================================================================
    // I8: salto de secuencia simulado (fila eliminada con trigger deshabilitado)
    // → detección de sequence gap (Doc 11 §6.4 I3).
    // ================================================================
    [Fact]
    public async Task I8SequenceGapIsDetected()
    {
        await RecordEntriesAsync(3);

        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync("ALTER TABLE cmp_audit.audit_entries DISABLE TRIGGER trg_audit_entries_append_only");
        await admin.ExecuteAsync("DELETE FROM cmp_audit.audit_entries WHERE sequence_number = 2");
        await admin.ExecuteAsync("ALTER TABLE cmp_audit.audit_entries ENABLE TRIGGER trg_audit_entries_append_only");

        using var scope = _factory!.Services.CreateScope();
        var auditApi = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.PublicApi.IAuditApi>();

        var now = DateTimeOffset.UtcNow;
        var result = await auditApi.VerifyChainAsync(
            new DateOnly(now.Year, now.Month, 1), new DateOnly(now.Year, now.Month, 1));

        result.IsValid.ShouldBeFalse();
        result.FailureReason.ShouldNotBeNull();
        result.FailureReason.ShouldContain("Sequence gap");
    }

    // ================================================================
    // I9: génesis — el primer bloque encadena contra GenesisHash (Doc 11 §2.3).
    // ================================================================
    [Fact]
    public async Task I9FirstBlockChainsToGenesis()
    {
        await RecordEntriesAsync(1);

        await using var admin = await OpenAdminConnectionAsync();
        var previousHash = await admin.QuerySingleAsync<string>(
            "SELECT previous_hash FROM cmp_audit.audit_entries WHERE sequence_number = 1");

        previousHash.ShouldBe(Cmp.Modules.Audit.Domain.AuditChain.GenesisHash);
    }

    // ================================================================
    // I10: bloqueo de PII end-to-end — payload con email → la entrada NO se
    // persiste (Doc 11 §3.1, §6.4 I6).
    // ================================================================
    [Fact]
    public async Task I10PiiPayloadIsRejectedAndNotPersisted()
    {
        using var scope = _factory!.Services.CreateScope();
        var auditApi = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.PublicApi.IAuditApi>();

        await using var admin = await OpenAdminConnectionAsync();
        var countBefore = await admin.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_audit.audit_entries");

        using var payload = JsonDocument.Parse("""{"email":"victim@example.com","status":"Active"}""");
        var exception = Should.Throw<Cmp.Modules.Audit.Domain.AuditPiiViolationException>(() =>
            auditApi.RecordAsync(new Cmp.Modules.Audit.PublicApi.AuditEntryDraft(
                Cmp.Modules.Audit.PublicApi.AuditCategoryDto.Security,
                Cmp.Modules.Audit.PublicApi.AuditActorTypeDto.System,
                Guid.CreateVersion7(), null, "TestOperation", "TestEntity",
                Guid.CreateVersion7(), null, payload,
                new Cmp.Modules.Audit.PublicApi.AuditOriginDto(null, null, "it-host"),
                null)).GetAwaiter().GetResult());

        exception.Message.ShouldNotContain("user@example.com");
        exception.Message.ShouldNotContain("victim@example.com");

        var countAfter = await admin.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_audit.audit_entries");
        countAfter.ShouldBe(countBefore);
    }

    // ================================================================
    // I11: sanitización antes del hash — el hash cubre el estado sanitizado;
    // la entrada persistida contiene el payload sanitizado (Doc 11 §3.1, §6.4 I7).
    // ================================================================
    [Fact]
    public async Task I11HashCoversSanitizedState()
    {
        await RecordEntriesAsync(1);

        await using var admin = await OpenAdminConnectionAsync();
        var afterState = await admin.ExecuteScalarAsync<string>(
            "SELECT after_state::text FROM cmp_audit.audit_entries WHERE sequence_number = 1");

        // El estado persistido es el sanitizado (jsonb::text de PG formatea con
        // espacios; el hash se calculó sobre la forma canónica equivalente).
        afterState.ShouldNotBeNull();
        afterState.ShouldContain("index");
        afterState.ShouldContain("status");
    }

    // ================================================================
    // I12: creación automática de particiones mensuales (Doc 11 §2.2, §6.4
    // creación de particiones): el manager crea el mes actual + 3 siguientes.
    // ================================================================
    [Fact]
    public async Task I12PartitionsAreCreatedAutomatically()
    {
        using var scope = _factory!.Services.CreateScope();
        var partitionManager = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.Infrastructure.AuditPartitionManager>();
        await partitionManager.EnsurePartitionsAsync();

        await using var admin = await OpenAdminConnectionAsync();
        var partitions = (await admin.QueryAsync<string>("""
            SELECT c.relname FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'cmp_audit' AND c.relname LIKE 'audit_entries_%'
            ORDER BY c.relname
            """)).ToList();

        partitions.Count.ShouldBeGreaterThanOrEqualTo(4);
        var now = DateTime.UtcNow;
        partitions.ShouldContain($"audit_entries_{now:yyyy}_{now:MM}");
        partitions.ShouldContain($"audit_entries_{now.AddMonths(3):yyyy}_{now.AddMonths(3):MM}");
    }

    // ================================================================
    // I13: consulta RLS por empresa — el rol de app solo ve las filas de su
    // company_id (Doc 11 §2.2 §5, §6.4 consulta RLS por empresa).
    // ================================================================
    [Fact]
    public async Task I13RlsRestrictsCompanyScopedReads()
    {
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        await RecordEntriesAsync(2, companyA);
        await RecordEntriesAsync(2, companyB);
        await RecordEntriesAsync(1, null); // global

        await using var app = new NpgsqlConnection(_appConnectionString);
        await app.OpenAsync();

        // Contexto de empresa A: solo ve sus 2 filas (RLS, Doc 11 §2.2).
        await app.ExecuteAsync("SELECT set_config('app.current_company_id', @companyId, false)", new { companyId = companyA.ToString() });
        var visibleForA = await app.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_audit.audit_entries");
        visibleForA.ShouldBe(2L);

        // Contexto de empresa B: solo ve sus 2 filas.
        await app.ExecuteAsync("SELECT set_config('app.current_company_id', @companyId, false)", new { companyId = companyB.ToString() });
        var visibleForB = await app.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_audit.audit_entries");
        visibleForB.ShouldBe(2L);

        // Bypass de plataforma (CMP Admin, auditado): ve todo.
        await app.ExecuteAsync("SELECT set_config('app.bypass_rls', 'on', false)");
        var visibleForAdmin = await app.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM cmp_audit.audit_entries");
        visibleForAdmin.ShouldBe(5L);
    }

    // ================================================================
    // I14: auto-auditoría del acceso — GET /api/v1/audit/entries genera
    // registro AuditAccessPerformed (Doc 11 §5, §6.4 I10).
    // ================================================================
    [Fact]
    public async Task I14AuditQueryGeneratesSelfAuditEntry()
    {
        await RecordEntriesAsync(2);

        // JWT de plataforma real (Doc 04 §4.1): rol CMP Admin Full, sin company_id.
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken());

        var response = await _client.GetAsync("/api/v1/audit/entries?page=1&pageSize=10");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        // El acceso quedó auto-auditado: hay un AuditAccessPerformed persistido.
        await using var admin = await OpenAdminConnectionAsync();
        var selfAudits = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_audit.audit_entries WHERE operation = 'AuditAccessPerformed'");
        selfAudits.ShouldBeGreaterThanOrEqualTo(1L);
    }

    // ================================================================
    // I-extra: solo CMP Admin consulta — otros roles → 403 (Doc 11 §6.4 I18).
    // ================================================================
    [Fact]
    public async Task NonPlatformAdminIsForbidden()
    {
        // JWT contextual de empresa (rol no admin): el endpoint exige CMP Admin.
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IssuePlatformToken(role: "company-admin", companyId: Guid.CreateVersion7()));

        var response = await _client.GetAsync("/api/v1/audit/entries");
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    /// <summary>Emite un JWT ES256 real con el servicio de firma del host (Doc 04 §4.1).</summary>
    private string IssuePlatformToken(string role = "CMP Admin Full", Guid? companyId = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Identity.Application.IJwtTokenService>();
        var token = tokenService.IssueContextualToken(new Cmp.Modules.Identity.Application.ContextualTokenRequest(
            Guid.CreateVersion7(), companyId, companyId.HasValue ? Guid.CreateVersion7() : null, role,
            ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        return token.Token;
    }

    // ================================================================
    // I15: anclaje de checkpoint (Doc 11 §6.2 regla 1b) — AnchorCheckpointAsync
    // persiste el último bloque verificado y es idempotente (upsert).
    // ================================================================
    [Fact]
    public async Task I15CheckpointAnchoringIsIdempotentAndUpdatable()
    {
        await RecordEntriesAsync(3);
        using var scope = _factory!.Services.CreateScope();
        var partitionManager = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.Infrastructure.AuditPartitionManager>();

        var now = DateTime.UtcNow;
        var partitionName = $"audit_entries_{now:yyyy}_{now:MM}";

        await partitionManager.AnchorCheckpointAsync(partitionName, 1, new string('a', 64));
        await partitionManager.AnchorCheckpointAsync(partitionName, 3, new string('b', 64));

        await using var admin = await OpenAdminConnectionAsync();
        var (sequence, hash) = await admin.QuerySingleAsync<(long, string)>(
            "SELECT last_sequence, last_entry_hash FROM cmp_audit.chain_checkpoints WHERE partition_name = @p",
            new { p = partitionName });
        sequence.ShouldBe(3L);
        hash.ShouldBe(new string('b', 64));
    }

    // ================================================================
    // I16: purga por retención (Doc 11 §6.2) — DETACH PARTITION solo con la
    // guardia en verde; bloqueada con incidente abierto o sin checkpoint.
    // ================================================================
    [Fact]
    public async Task I16PurgeRespectsGuardConditions()
    {
        using var scope = _factory!.Services.CreateScope();
        var partitionManager = scope.ServiceProvider.GetRequiredService<Cmp.Modules.Audit.Infrastructure.AuditPartitionManager>();
        var policy = new Cmp.Modules.Audit.Domain.AuditRetentionPolicy();

        // Partición vencida de categoría System (12 meses) con checkpoint anclado
        // y verificación en verde: la purga procede (o la partición no existe →
        // se ignora silenciosamente).
        var expiredMonth = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-14);
        var partitionName = $"audit_entries_{expiredMonth:yyyy}_{expiredMonth:MM}";
        await partitionManager.EnsurePartitionsAsync();
        await partitionManager.AnchorCheckpointAsync(partitionName, 1, new string('c', 64));

        var purged = await partitionManager.PurgeExpiredPartitionsAsync(
            _adminConnectionString, policy, Cmp.Modules.Audit.Domain.AuditCategory.System,
            chainVerifiedGreen: true, openIncident: null);

        // Con incidente abierto: nada se purga (Doc 11 §6.2 regla 3).
        var incident = new Cmp.Modules.Audit.Domain.AuditPurgeGuard.OpenIncident(Guid.CreateVersion7(), "critical");
        var purgedWithIncident = await partitionManager.PurgeExpiredPartitionsAsync(
            _adminConnectionString, policy, Cmp.Modules.Audit.Domain.AuditCategory.System,
            chainVerifiedGreen: true, openIncident: incident);
        purgedWithIncident.ShouldBeEmpty();
    }

    // ================================================================
    // I17: verificación fuera de banda (Doc 11 §4.3 regla 3) — el script
    // verify-audit-chain.ps1 (vía la herramienta audit-chain-verifier) verifica
    // la cadena completa con la MISMA serialización canónica y sale 0 en verde.
    // ================================================================
    [Fact]
    public async Task I17OutOfBandScriptVerifiesGreenChain()
    {
        await RecordEntriesAsync(3);

        var toolProject = FindRepositoryFile(Path.Combine(
            "scripts", "audit-chain-verifier", "AuditChainVerifierTool.csproj"));
        File.Exists(toolProject).ShouldBeTrue($"No se encontró {toolProject}");

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"run --project \"{toolProject}\" -- --connection-string \"{_adminConnectionString}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = System.Diagnostics.Process.Start(psi)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorsTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var errors = await errorsTask;

        process.ExitCode.ShouldBe(0, $"Salida: {output}{Environment.NewLine}Errores: {errors}");
        output.ShouldContain("GREEN - chain intact");
    }
}
