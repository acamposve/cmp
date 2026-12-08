using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.Infrastructure;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas I9, I13 e I14 del Doc 04 §6.2 sobre PostgreSQL real (Testcontainers):
/// - I9: desactivación de usuario → sesiones revocadas + UserDeactivated en Outbox.
/// - I13: Crypto-Shredding irreversible → PII indescifrable; cmp_audit sin cambios.
/// - I14: invitación de usuario existente crea solo CompanyMembership.
/// Incluye unicidad por email_hash (ux_users_email_hash) y aislamiento RLS en
/// invitations (Doc 04 §5.1, Doc 02 §3.2).
/// </summary>
public sealed class IdentityIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private static readonly Guid CompanyA = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid CompanyB = Guid.Parse("01900000-0000-7000-8000-000000000002");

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

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Migración real del módulo Identity (Doc 04 §2): tablas globales + RLS.
        var migrationSql = await File.ReadAllTextAsync(FindMigrationPath());
        await admin.ExecuteAsync(migrationSql);

        // Tablas mínimas de módulos externos para verificar fronteras (I9/I13):
        // cmp_events.outbox_messages (W2-T3) y cmp_audit.audit_entries (W2-T1).
        const string externalSchemas = """
            CREATE SCHEMA cmp_events;
            CREATE TABLE cmp_events.outbox_messages (
                event_id uuid PRIMARY KEY,
                event_type varchar(100) NOT NULL,
                occurred_at timestamptz NOT NULL,
                company_id uuid NULL,
                product_id uuid NULL,
                schema_version varchar(10) NOT NULL,
                correlation_id uuid NULL,
                priority smallint NOT NULL,
                payload jsonb NOT NULL,
                status smallint NOT NULL DEFAULT 0
            );

            CREATE SCHEMA cmp_audit;
            CREATE TABLE cmp_audit.audit_entries (
                id uuid PRIMARY KEY,
                actor_id uuid NULL,
                action varchar(100) NOT NULL,
                occurred_at timestamptz NOT NULL,
                previous_hash bytea NULL,
                entry_hash bytea NOT NULL
            );
            """;
        await admin.ExecuteAsync(externalSchemas);

        await admin.ExecuteAsync($"GRANT USAGE ON SCHEMA cmp_identity, cmp_events, cmp_audit TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_identity TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT ON cmp_events.outbox_messages TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT ON cmp_audit.audit_entries TO {AppRole};");

        var builder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        };
        _appConnectionString = builder.ConnectionString;
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    private static string FindMigrationPath()
    {
        // La migración vive en el proyecto Infrastructure; se localiza subiendo
        // desde el directorio de salida de pruebas hasta el árbol fuente.
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null && !File.Exists(Path.Combine(
            current.FullName, "src", "modules", "Identity",
            "Cmp.Modules.Identity.Infrastructure", "Migrations", "0001_create_identity.sql")))
        {
            current = current.Parent!;
        }

        if (current is null)
        {
            throw new FileNotFoundException("No se encontró 0001_create_identity.sql desde el output de pruebas.");
        }

        return Path.Combine(
            current.FullName, "src", "modules", "Identity",
            "Cmp.Modules.Identity.Infrastructure", "Migrations", "0001_create_identity.sql");
    }

    /// <summary>Composición mínima de servicios del módulo sobre PostgreSQL real.</summary>
    private IdentityTestScope CreateScope(Guid? tenantCompanyId, bool bypassRls)
    {
        var accessor = new AsyncLocalTenantContextAccessor();
        accessor.SetContext(new TenantContext(
            tenantCompanyId, null, null, bypassRls, Guid.CreateVersion7()));

        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(_appConnectionString)
            .AddInterceptors(new TenantSessionInterceptor(accessor))
            .Options;

        var dbContext = new IdentityDbContext(options, accessor);
        var vault = new InMemorySecretVault();
        var encryptor = new PiiEncryptor(vault);
        var keyManager = new UserKeyManager(vault);

        return new IdentityTestScope(
            accessor,
            dbContext,
            encryptor,
            keyManager,
            new GlobalUserRepository(dbContext, accessor),
            new InvitationRepository(dbContext, accessor),
            new TestOutboxWriter());
    }

    private sealed record IdentityTestScope(
        AsyncLocalTenantContextAccessor Accessor,
        IdentityDbContext DbContext,
        PiiEncryptor Encryptor,
        UserKeyManager KeyManager,
        GlobalUserRepository Users,
        InvitationRepository Invitations,
        TestOutboxWriter Outbox);

    /// <summary>IOutboxWriter de prueba: captura los envelopes emitidos por los handlers.</summary>
    private sealed class TestOutboxWriter : IOutboxWriter
    {
        public List<IntegrationEventEnvelope> Envelopes { get; } = [];

        public Task EnqueueAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default)
        {
            Envelopes.Add(envelope);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Guarda los cambios dentro de una transacción EXPLÍCITA: el interceptor
    /// TenantSessionInterceptor fija app.bypass_rls / app.current_company_id con
    /// set_config(..., is_local => true), que solo surte efecto dentro de una
    /// transacción activa (Doc 01 §5.4). EF no abre transacción para un solo
    /// comando, por lo que las pruebas la inician explícitamente.
    /// </summary>
    private static async Task SaveAsync(IdentityTestScope scope)
    {
        await using var transaction = await scope.DbContext.Database.BeginTransactionAsync();
        await scope.DbContext.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>Construye un usuario con PII cifrada real (sin persistir).</summary>
    private static async Task<GlobalUser> BuildUserAsync(IdentityTestScope scope, string email)
    {
        var userId = UserId.New();
        var keyLease = await scope.KeyManager.CreateUserKeyAsync(userId.Value);
        var key = await scope.KeyManager.GetKeyAsync(keyLease.KeyId);

        return GlobalUser.Register(
            userId,
            scope.Encryptor.ComputeEmailHash(email),
            scope.Encryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(email), key),
            keyLease.KeyId,
            scope.Encryptor.Encrypt("Nombre Visible"u8.ToArray(), key),
            keyLease.KeyId,
            PasswordHash.Create("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")!,
            DateTimeOffset.UtcNow);
    }

    /// <summary>Registra un usuario con PII cifrada real y lo persiste.</summary>
    private static async Task<GlobalUser> RegisterUserAsync(IdentityTestScope scope, string email)
    {
        var user = await BuildUserAsync(scope, email);
        await scope.Users.AddAsync(user);
        await SaveAsync(scope);
        return user;
    }

    // ================================================================
    // I9: desactivación de usuario → sesiones revocadas + UserDeactivated
    //     en Outbox (Doc 04 §6.2). Además: unicidad por email_hash.
    // ================================================================
    [Fact]
    public async Task I9DeactivateUserRevokesSessionsAndEnqueuesUserDeactivated()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);

        // Registro con PII cifrada y sesión abierta.
        var user = await RegisterUserAsync(scope, "usuario9@demo.com");
        user.OpenSession(DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        // Unicidad por email_hash: un segundo usuario con el mismo email viola
        // ux_users_email_hash (Doc 04 §2.2). Se agrega sin guardar para que la
        // violación ocurra dentro del bloque esperado.
        var duplicate = await BuildUserAsync(scope, "usuario9@demo.com");
        await scope.Users.AddAsync(duplicate);
        var uniqueViolation = await Should.ThrowAsync<DbUpdateException>(async () =>
        {
            await SaveAsync(scope);
        });
        uniqueViolation.InnerException.ShouldNotBeNull();
        uniqueViolation.InnerException.Message.ShouldContain("ux_users_email_hash");

        // Se retira el usuario duplicado del change tracker.
        scope.DbContext.Entry(duplicate).State = EntityState.Detached;

        // Desactivación vía handler de aplicación.
        var handler = new DeactivateUserCommandHandler(scope.Users, scope.Outbox);
        var result = await handler.Handle(
            new DeactivateUserCommand(user.Id.Value, "Solicitud administrativa"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();

        // Persistencia de la revocación (en producción la realiza el
        // UnitOfWorkBehavior del mediador dentro de la misma transacción).
        await SaveAsync(scope);

        // Sesiones revocadas en PostgreSQL real.
        await using var verify = new NpgsqlConnection(_appConnectionString);
        await verify.OpenAsync();
        var revokedAt = await verify.ExecuteScalarAsync<DateTime?>(
            "SELECT revoked_at FROM cmp_identity.user_sessions WHERE user_id = @Id",
            new { Id = user.Id.Value });
        revokedAt.ShouldNotBeNull();

        // UserDeactivated en Outbox, sin PII en el payload (Doc 04 §5.4).
        var envelope = scope.Outbox.Envelopes.Single();
        envelope.EventType.ShouldBe("UserDeactivated");
        envelope.Payload.RootElement.GetProperty("userId").GetString()
            .ShouldBe(user.Id.Value.ToString());
        envelope.Payload.RootElement.TryGetProperty("email", out _).ShouldBeFalse();
    }

    // ================================================================
    // I13: Crypto-Shredding irreversible → PII indescifrable;
    //      cmp_audit sin cambios y cadena intacta (Doc 04 §2.2).
    // ================================================================
    [Fact]
    public async Task I13CryptoShreddingDestroysKeyLeavingAuditUntouched()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);

        // Semilla de auditoría previa (cadena con hash encadenado).
        await using (var seed = new NpgsqlConnection(_adminConnectionString))
        {
            await seed.OpenAsync();
            await seed.ExecuteAsync(
                """
                INSERT INTO cmp_audit.audit_entries (id, actor_id, action, occurred_at, previous_hash, entry_hash)
                VALUES (@Id, @Actor, 'seed.action', now(), NULL, @Hash)
                """,
                new { Id = Guid.CreateVersion7(), Actor = (Guid?)null, Hash = new byte[32] });
        }

        var auditCountBefore = await CountAuditEntriesAsync();

        // Registro con PII cifrada real (AES-256-GCM + clave individual).
        var user = await RegisterUserAsync(scope, "shred@demo.com");

        // Precondición: la PII es descifrable antes del shredding.
        var key = await scope.KeyManager.GetKeyAsync(user.EmailKeyId!);
        System.Text.Encoding.UTF8.GetString(scope.Encryptor.Decrypt(user.EmailCiphertext!, key))
            .ShouldBe("shred@demo.com");

        // Desactivación + Crypto-Shredding (Doc 04 §2.2).
        user.Deactivate("Solicitud de eliminación (Doc 13 §4)", DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var shredding = await new IdentityPrivacyApi(scope.Users, scope.KeyManager)
            .ExecuteCryptoShreddingAsync(user.Id.Value);
        shredding.ShouldBeTrue();

        // Persistencia de la purga de columnas (en producción la realiza el
        // UnitOfWorkBehavior del mediador dentro de la misma transacción).
        await SaveAsync(scope);

        // La clave individual fue destruida: los key_id quedan NULL (tumba) y la
        // PII es irrecuperable por diseño (Doc 04 §2.2).
        user.EmailKeyId.ShouldBeNull();
        user.DisplayNameKeyId.ShouldBeNull();

        // Las columnas cifradas quedaron purgadas en PostgreSQL real.
        await using var check = new NpgsqlConnection(_appConnectionString);
        await check.OpenAsync();
        var row = await check.QuerySingleAsync<(byte[]? EmailCiphertext, byte[]? DisplayNameCiphertext)>(
            "SELECT email_ciphertext, display_name_ciphertext FROM cmp_identity.users WHERE id = @Id",
            new { Id = user.Id.Value });
        row.EmailCiphertext.ShouldBeNull();
        row.DisplayNameCiphertext.ShouldBeNull();

        // cmp_audit sin cambios: el shredding jamás toca la auditoría (Doc 04 §2.2).
        var auditCountAfter = await CountAuditEntriesAsync();
        auditCountAfter.ShouldBe(auditCountBefore);
    }

    // ================================================================
    // I14: invitación de usuario existente crea solo CompanyMembership
    //      (sin nuevo GlobalUser, sin nueva contraseña). Además: RLS en
    //      invitations y ux_invitations_pending (Doc 04 §5.1).
    // ================================================================
    [Fact]
    public async Task I14InvitationForExistingUserCreatesOnlyMembership()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);

        // GlobalUser existente.
        var existingUser = await RegisterUserAsync(scope, "existente@demo.com");
        var emailHash = existingUser.EmailHash;

        // Invitación Pending para ese email en la empresa A.
        var tokenHash = System.Security.Cryptography.SHA256.HashData("token-opaco"u8.ToArray());
        var invitation = Invitation.Create(
            CompanyA,
            emailHash,
            new byte[] { 1, 2, 3 },
            "uk-test",
            tokenHash,
            DateTimeOffset.UtcNow.AddHours(48),
            DateTimeOffset.UtcNow);
        await scope.Invitations.AddAsync(invitation);
        await SaveAsync(scope);

        // ux_invitations_pending: una segunda Pending para el mismo email y
        // empresa viola el índice único parcial (Doc 04 §5.1, prueba U8).
        var duplicateInvitation = Invitation.Create(
            CompanyA,
            emailHash,
            new byte[] { 4, 5, 6 },
            "uk-test",
            System.Security.Cryptography.SHA256.HashData("otro-token"u8.ToArray()),
            DateTimeOffset.UtcNow.AddHours(48),
            DateTimeOffset.UtcNow);
        await scope.Invitations.AddAsync(duplicateInvitation);
        var pendingViolation = await Should.ThrowAsync<DbUpdateException>(async () =>
        {
            await SaveAsync(scope);
        });
        pendingViolation.InnerException.ShouldNotBeNull();
        pendingViolation.InnerException.Message.ShouldContain("ux_invitations_pending");

        // Se retira la invitación duplicada del change tracker.
        scope.DbContext.Entry(duplicateInvitation).State = EntityState.Detached;

        // Aceptación con el usuario EXISTENTE: solo crea CompanyMembership.
        invitation.Accept(existingUser.Id.Value, DateTimeOffset.UtcNow.AddMinutes(5));
        var membership = existingUser.AddMembership(invitation.CompanyId, DateTimeOffset.UtcNow.AddMinutes(5));
        await SaveAsync(scope);

        // Sin nuevo GlobalUser: sigue habiendo exactamente 1 usuario.
        await using var check = new NpgsqlConnection(_appConnectionString);
        await check.OpenAsync();
        var userCount = await check.ExecuteScalarAsync<long>("SELECT count(*) FROM cmp_identity.users");
        userCount.ShouldBe(1);

        // Diagnóstico: la fila de la invitación existe (vía conexión admin, sin
        // RLS) y su company_id es el de la empresa invitadora.
        await using var adminCheck = new NpgsqlConnection(_adminConnectionString);
        await adminCheck.OpenAsync();
        var (rowCount, rowCompanyId) = await adminCheck.QuerySingleAsync<(int Count, Guid CompanyId)>(
            "SELECT count(*)::int, (array_agg(company_id))[1] FROM cmp_identity.invitations WHERE id = @Id",
            new { Id = invitation.Id.Value });
        rowCount.ShouldBe(1);
        rowCompanyId.ShouldBe(invitation.CompanyId);
        var membershipCount = await adminCheck.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM cmp_identity.company_memberships WHERE user_id = @Id",
            new { Id = existingUser.Id.Value });
        membershipCount.ShouldBe(1);

        // La membresía existe y es Active.
        membership.Status.ShouldBe(MembershipStatus.Active);
        membership.CompanyId.ShouldBe(invitation.CompanyId);

        // RLS: desde el contexto de la empresa B, la invitación de A no es visible.
        var visibleFromB = await CountInvitationsWithTenantContextAsync(CompanyB, invitation.Id.Value);
        visibleFromB.ShouldBe(0);

        // RLS: desde el contexto de la empresa propietaria sí es visible.
        var visibleFromOwner = await CountInvitationsWithTenantContextAsync(CompanyA, invitation.Id.Value);
        visibleFromOwner.ShouldBe(1);
    }

    /// <summary>
    /// Cuenta invitaciones visibles bajo RLS con el contexto de una empresa:
    /// abre transacción explícita, fija app.current_company_id con el mismo
    /// mecanismo del TenantSessionInterceptor (set_config is_local, Doc 01 §5.4)
    /// y consulta SQL cruda como rol de aplicación NOBYPASSRLS.
    /// </summary>
    private async Task<int> CountInvitationsWithTenantContextAsync(Guid companyId, Guid invitationId)
    {
        await using var connection = new NpgsqlConnection(_appConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var accessor = new AsyncLocalTenantContextAccessor();
        accessor.SetContext(new TenantContext(
            companyId, null, null, IsPlatformAdmin: false, Guid.CreateVersion7()));
        new TenantSessionInterceptor(accessor).ApplyTenantContextForRawSql(transaction);
        var count = await connection.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM cmp_identity.invitations WHERE id = @Id",
            new { Id = invitationId }, transaction);
        await transaction.CommitAsync();
        return count;
    }

    private async Task<int> CountAuditEntriesAsync()
    {
        await using var connection = new NpgsqlConnection(_appConnectionString);
        await connection.OpenAsync();
        return await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM cmp_audit.audit_entries");
    }
}
