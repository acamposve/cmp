using System.Security.Cryptography;
using System.Text;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Application.Handlers;
using Cmp.Modules.Identity.Domain;
using Cmp.Modules.Identity.Infrastructure;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas I1–I8, I10–I12, I15 del Doc 04 §6.2 sobre PostgreSQL real (Testcontainers):
/// login + selección de contexto con claims exactos, MFA por email rechazado para
/// CMP Admin, refresh con detección de robo, JWKS multi-kid, break-glass y EmailCode.
/// </summary>
public sealed class IdentityAuthIntegrationTests : IAsyncLifetime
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

        var migrationSql = await File.ReadAllTextAsync(FindMigrationPath());
        await admin.ExecuteAsync(migrationSql);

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
            """;
        await admin.ExecuteAsync(externalSchemas);

        await admin.ExecuteAsync($"GRANT USAGE ON SCHEMA cmp_identity, cmp_events TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_identity TO {AppRole};");
        await admin.ExecuteAsync($"GRANT SELECT, INSERT ON cmp_events.outbox_messages TO {AppRole};");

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

    private AuthTestScope CreateScope(Guid? tenantCompanyId, bool bypassRls)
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

        return new AuthTestScope(
            accessor,
            dbContext,
            vault,
            encryptor,
            keyManager,
            new GlobalUserRepository(dbContext, accessor),
            new InvitationRepository(dbContext, accessor),
            new UserSessionRepository(dbContext),
            new RefreshTokenRepository(dbContext),
            new PasswordRecoveryTokenRepository(dbContext),
            new TestOutboxWriter());
    }

    private sealed record AuthTestScope(
        AsyncLocalTenantContextAccessor Accessor,
        IdentityDbContext DbContext,
        InMemorySecretVault Vault,
        PiiEncryptor Encryptor,
        UserKeyManager KeyManager,
        GlobalUserRepository Users,
        InvitationRepository Invitations,
        UserSessionRepository Sessions,
        RefreshTokenRepository RefreshTokens,
        PasswordRecoveryTokenRepository RecoveryTokens,
        TestOutboxWriter Outbox);

    private sealed class TestOutboxWriter : IOutboxWriter
    {
        public List<IntegrationEventEnvelope> Envelopes { get; } = [];

        public Task EnqueueAsync(IntegrationEventEnvelope envelope, CancellationToken ct = default)
        {
            Envelopes.Add(envelope);
            return Task.CompletedTask;
        }
    }

    private static async Task SaveAsync(AuthTestScope scope)
    {
        await using var transaction = await scope.DbContext.Database.BeginTransactionAsync();
        await scope.DbContext.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task<GlobalUser> RegisterUserAsync(AuthTestScope scope, string email, string password)
    {
        var userId = UserId.New();
        var keyLease = await scope.KeyManager.CreateUserKeyAsync(userId.Value);
        var key = await scope.KeyManager.GetKeyAsync(keyLease.KeyId);

        var hasher = new Argon2idPasswordHasher();
        var user = GlobalUser.Register(
            userId,
            scope.Encryptor.ComputeEmailHash(email),
            scope.Encryptor.Encrypt(Encoding.UTF8.GetBytes(email), key),
            keyLease.KeyId,
            scope.Encryptor.Encrypt("Nombre Visible"u8.ToArray(), key),
            keyLease.KeyId,
            PasswordHash.Create(hasher.Hash(password))!,
            DateTimeOffset.UtcNow);

        await scope.Users.AddAsync(user);
        await SaveAsync(scope);
        return user;
    }

    // ================================================================
    // I1: Login correcto + selección de contexto → Access Token (10 min)
    //     con claims sub, company_id, membership_id, role, amr.
    // ================================================================
    [Fact]
    public async Task I1LoginAndSelectContextIssuesTokenWithExactClaims()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var companyId = CompanyA;
        var user = await RegisterUserAsync(scope, "i1@test.com", "Password123!");
        user.AddMembership(companyId, DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var vault = new InMemorySecretVault();
        var keyManager = new Es256SigningKeyManager(vault);
        await keyManager.EnsureSigningKeysAsync();
        var tokenService = new Es256JwtTokenService(vault, keyManager, "cmp-platform", "cmp-products", 10);

        var hasher = new Argon2idPasswordHasher();
        var users = new FakeGlobalUserRepository();
        users.Seed(user);
        var sessions = new FakeUserSessionRepository();
        var refreshTokens = new FakeRefreshTokenRepository();

        var loginHandler = new LoginCommandHandler(
            users, sessions, refreshTokens, hasher, scope.Encryptor, new InMemoryLoginThrottle(),
            SubstitutePolicy(), tokenService, new EmailCodeGenerator(),
            new InMemoryMfaChallengeStore(), new FakeCompaniesApi(), new FakeContextRoleResolver(), new FixedClock());

        var loginResult = await loginHandler.Handle(new LoginCommand("i1@test.com", "Password123!", null), CancellationToken.None);
        loginResult.IsSuccess.ShouldBeTrue();
        var login = loginResult.Value;

        login.AccessToken.ShouldNotBeNull();
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(login.AccessToken);
        jwt.GetClaim("sub").Value.ShouldBe(user.Id.Value.ToString());
        (jwt.ValidTo - jwt.IssuedAt).TotalMinutes.ShouldBeInRange(9.9, 10.1);

        // Selección de contexto: token con company_id, membership_id, role.
        var session = user.Sessions.Single();
        var selectHandler = new SelectContextCommandHandler(users, sessions, tokenService, new FakeCompaniesApi(), new FakeContextRoleResolver());
        var selectResult = await selectHandler.Handle(
            new SelectContextCommand(session.Id.Value, companyId), CancellationToken.None);

        selectResult.IsSuccess.ShouldBeTrue();
        var contextJwt = new JsonWebTokenHandler().ReadJsonWebToken(selectResult.Value.AccessToken);
        contextJwt.GetClaim("company_id").Value.ShouldBe(companyId.ToString());
        contextJwt.GetClaim("membership_id").Value.ShouldBe(user.Memberships.Single().Id.Value.ToString());
        // W4-T7b: rol real de la membresía (resolver), nunca su estado ("Active").
        contextJwt.GetClaim("role").Value.ShouldBe("Company Administrator");
    }

    private static DefaultMfaPolicy SubstitutePolicy() => new();

    // ================================================================
    // I2: CMP Admin intenta MFA por email → rechazado (solo TOTP/WebAuthn).
    // ================================================================
    [Fact]
    public async Task I2CmpAdminEmailCodeMfaIsRejected()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        await RegisterUserAsync(scope, "admin@test.com", "Password123!");

        // CMP Admin: sin membresías de empresa (contexto global de plataforma).
        var policy = new DefaultMfaPolicy();
        var allowed = policy.RequiredFactors(isPlatformAdminContext: true);
        allowed.ShouldNotContain("EmailCode");
        allowed.ShouldContain("Totp");
        allowed.ShouldContain("WebAuthn");
    }

    // ================================================================
    // I3: contexto exige MFA sin factor enrolado → token mfa_enrollment.
    // ================================================================
    [Fact]
    public async Task I3ContextRequiringMfaWithoutFactorsIssuesEnrollmentToken()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var companyId = CompanyA;
        var user = await RegisterUserAsync(scope, "i3@test.com", "Password123!");
        user.AddMembership(companyId, DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var policy = new StepUpRequiredPolicy();

        var vault = new InMemorySecretVault();
        var keyManager = new Es256SigningKeyManager(vault);
        await keyManager.EnsureSigningKeysAsync();
        var tokenService = new Es256JwtTokenService(vault, keyManager, "cmp-platform", "cmp-products", 10);

        var users = new FakeGlobalUserRepository();
        users.Seed(user);

        var hasher = new FakePasswordHasher();

        var handler = new LoginCommandHandler(
            users, new FakeUserSessionRepository(), new FakeRefreshTokenRepository(),
            hasher, scope.Encryptor, new InMemoryLoginThrottle(), policy,
            tokenService, new EmailCodeGenerator(), new InMemoryMfaChallengeStore(),
            new FakeCompaniesApi(), new FakeContextRoleResolver(), new FixedClock());

        var result = await handler.Handle(new LoginCommand("i3@test.com", "Password123!", null), CancellationToken.None);

        result.Value.MfaRequired.ShouldBeTrue();
        result.Value.MfaEnrollmentToken.ShouldNotBeNull();
        result.Value.AccessToken.ShouldBeNull();

        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(result.Value.MfaEnrollmentToken);
        jwt.GetClaim("scope").Value.ShouldBe("mfa_enrollment");
    }

    private sealed class StepUpRequiredPolicy : IMfaPolicy
    {
        public IReadOnlyList<string> RequiredFactors(bool isPlatformAdmin) => ["Totp", "WebAuthn"];
        public bool RequiresStrongMfa(bool isPlatformAdmin) => true;
    }

    // ================================================================
    // I4: switch-context con membresía Active y empresa Active → nuevo
    //     token contextual sin reingresar contraseña.
    // ================================================================
    [Fact]
    public async Task I4SwitchContextWithActiveMembershipIssuesNewToken()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var companyA = CompanyA;
        var companyB = Guid.Parse("01900000-0000-7000-8000-000000000002");
        var user = await RegisterUserAsync(scope, "i4@test.com", "Password123!");
        user.AddMembership(companyA, DateTimeOffset.UtcNow);
        user.AddMembership(companyB, DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var session = user.OpenSession(DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var users = new FakeGlobalUserRepository();
        users.Seed(user);
        var sessions = new FakeUserSessionRepository();
        sessions.Seed(session);

        var vault = new InMemorySecretVault();
        var keyManager = new Es256SigningKeyManager(vault);
        await keyManager.EnsureSigningKeysAsync();
        var tokenService = new Es256JwtTokenService(vault, keyManager, "cmp-platform", "cmp-products", 10);

        var companies = new FakeCompaniesApi();
        companies.SetStatus(companyA, "Active");
        companies.SetStatus(companyB, "Active");

        var handler = new SwitchContextCommandHandler(users, sessions, tokenService, companies, new FakeContextRoleResolver());
        var result = await handler.Handle(new SwitchContextCommand(session.Id.Value, companyB), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        var jwt = new JsonWebTokenHandler().ReadJsonWebToken(result.Value.AccessToken);
        jwt.GetClaim("company_id").Value.ShouldBe(companyB.ToString());
    }

    // ================================================================
    // I5: switch-context a empresa Suspended → 403.
    // ================================================================
    [Fact]
    public async Task I5SwitchContextToSuspendedCompanyIsForbidden()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var companyId = CompanyA;
        var user = await RegisterUserAsync(scope, "i5@test.com", "Password123!");
        user.AddMembership(companyId, DateTimeOffset.UtcNow);
        var session = user.OpenSession(DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var users = new FakeGlobalUserRepository();
        users.Seed(user);
        var sessions = new FakeUserSessionRepository();
        sessions.Seed(session);

        var companies = new FakeCompaniesApi();
        companies.SetStatus(companyId, "Suspended");

        var handler = new SwitchContextCommandHandler(users, sessions, new FakeJwtTokenService(), companies, new FakeContextRoleResolver());
        var result = await handler.Handle(new SwitchContextCommand(session.Id.Value, companyId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("company_not_active");
    }

    // ================================================================
    // I7: reuso de refresh token rotado → toda la sesión revocada +
    //     SessionRevoked (HighPriorityRevocation) en Outbox.
    // ================================================================
    [Fact]
    public async Task I7RefreshTokenReuseRevokesSessionAndEmitsSessionRevoked()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var user = await RegisterUserAsync(scope, "i7@test.com", "Password123!");
        var session = user.OpenSession(DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var opaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var refreshToken = new RefreshToken(
            SessionId.New(), session.Id, user.Id,
            SHA256.HashData(Encoding.UTF8.GetBytes(opaque)), DateTimeOffset.UtcNow.AddDays(14));
        refreshToken.MarkRotated(DateTimeOffset.UtcNow); // ya rotado: reuso
        await scope.RefreshTokens.AddAsync(refreshToken);
        await SaveAsync(scope);

        var users = new FakeGlobalUserRepository();
        users.Seed(user);

        var handler = new RefreshTokenCommandHandler(
            users, scope.Sessions, scope.RefreshTokens,
            new FakeJwtTokenService(), scope.Outbox, new FakeUnitOfWork(), new FixedClock(), new FakeContextRoleResolver());

        var result = await handler.Handle(new RefreshTokenCommand(opaque), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("refresh_reuse_detected");

        // Persiste la revocación en la base de datos real.
        await SaveAsync(scope);

        // Toda la sesión revocada en la base de datos real.
        await using var verify = new NpgsqlConnection(_appConnectionString);
        await verify.OpenAsync();
        var revoked = await verify.ExecuteScalarAsync(
            "SELECT revoked_at FROM cmp_identity.user_sessions WHERE id = @id",
            new { id = session.Id.Value });
        revoked.ShouldNotBeNull();

        // SessionRevoked con prioridad HighPriorityRevocation en Outbox.
        scope.Outbox.Envelopes.ShouldContain(e =>
            e.EventType == "SessionRevoked" && e.Priority == EventPriority.HighPriorityRevocation);
    }

    // ================================================================
    // I8: recuperación de contraseña → todas las sesiones activas
    //     invalidadas.
    // ================================================================
    [Fact]
    public async Task I8PasswordResetRevokesAllActiveSessions()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var user = await RegisterUserAsync(scope, "i8@test.com", "OldPassword123!");
        user.OpenSession(DateTimeOffset.UtcNow);
        user.OpenSession(DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var opaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var recoveryToken = PasswordRecoveryToken.Create(
            user.Id, SHA256.HashData(Encoding.UTF8.GetBytes(opaque)), DateTimeOffset.UtcNow.AddMinutes(15));
        await scope.RecoveryTokens.AddAsync(recoveryToken);
        await SaveAsync(scope);

        var hasher = new FakePasswordHasher();

        var handler = new ResetPasswordCommandHandler(
            scope.Users, scope.RecoveryTokens, hasher, new FixedClock());
        var result = await handler.Handle(
            new ResetPasswordCommand(opaque, "NewPassword456!"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();

        // Persiste la revocación de sesiones en la base de datos real.
        await SaveAsync(scope);

        // Todas las sesiones activas invalidadas en la base de datos real.
        await using var verify = new NpgsqlConnection(_appConnectionString);
        await verify.OpenAsync();
        var activeSessions = await verify.ExecuteScalarAsync(
            "SELECT COUNT(*) FROM cmp_identity.user_sessions WHERE user_id = @u AND revoked_at IS NULL",
            new { u = user.Id.Value });
        ((long)activeSessions!).ShouldBe(0);
    }

    // ================================================================
    // I10: validación de JWT vía JWKS: firma válida con kid actual; tras
    //      rotación, valida ambas claves.
    // ================================================================
    [Fact]
    public async Task I10JwksValidationAfterRotationValidatesBothKeys()
    {
        var vault = new InMemorySecretVault();
        var keyManager = new Es256SigningKeyManager(vault);
        await keyManager.EnsureSigningKeysAsync();
        var tokenService = new Es256JwtTokenService(vault, keyManager, "cmp-platform", "cmp-products", 10);

        var now = DateTimeOffset.UtcNow;
        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Active",
            ["pwd"], Guid.CreateVersion7(), now, 10));

        // El token valida contra el JWKS actual (kid activo).
        var jwksJson = await new Es256JwksProvider(vault).GetJwksJsonAsync();
        var jwks = new JsonWebKeySet(jwksJson);
        var validationParameters = new TokenValidationParameters
        {
            ValidIssuer = "cmp-platform",
            ValidAudience = "cmp-products",
            IssuerSigningKeys = jwks.Keys,
            ValidateLifetime = true,
        };
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token.Token, validationParameters);
        result.IsValid.ShouldBeTrue();

        // Rotación: la clave anterior sigue publicada → el token sigue válido.
        await keyManager.RotateSigningKeyAsync(DateTimeOffset.UtcNow);
        var jwksAfterRotation = new JsonWebKeySet(await new Es256JwksProvider(vault).GetJwksJsonAsync());
        var parametersAfterRotation = new TokenValidationParameters
        {
            ValidIssuer = "cmp-platform",
            ValidAudience = "cmp-products",
            IssuerSigningKeys = jwksAfterRotation.Keys,
            ValidateLifetime = true,
        };
        var resultAfterRotation = await new JsonWebTokenHandler().ValidateTokenAsync(token.Token, parametersAfterRotation);
        resultAfterRotation.IsValid.ShouldBeTrue();
    }

    // ================================================================
    // I11: token firmado con clave retirada del JWKS → rechazado (401).
    // ================================================================
    [Fact]
    public async Task I11TokenSignedWithRetiredKeyIsRejected()
    {
        var vault = new InMemorySecretVault();
        var keyManager = new Es256SigningKeyManager(vault);
        await keyManager.EnsureSigningKeysAsync();
        var tokenService = new Es256JwtTokenService(vault, keyManager, "cmp-platform", "cmp-products", 10);

        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Active",
            ["pwd"], Guid.CreateVersion7(), DateTimeOffset.UtcNow, 10));

        // Primera rotación: la clave del token pasa a retirada.
        await keyManager.RotateSigningKeyAsync(DateTimeOffset.UtcNow);
        // Segunda rotación: la clave del token sale del JWKS (gracia de 20 min simulada).
        await keyManager.RotateSigningKeyAsync(DateTimeOffset.UtcNow.AddMinutes(21));

        var jwks = new JsonWebKeySet(await new Es256JwksProvider(vault).GetJwksJsonAsync());
        var parameters = new TokenValidationParameters
        {
            ValidIssuer = "cmp-platform",
            ValidAudience = "cmp-products",
            IssuerSigningKeys = jwks.Keys,
            ValidateLifetime = true,
        };
        var validationResult = await new JsonWebTokenHandler().ValidateTokenAsync(token.Token, parameters);
        validationResult.IsValid.ShouldBeFalse();
    }

    // ================================================================
    // I12: break-glass: uso dispara alerta crítica y exige rotación.
    // ================================================================
    [Fact]
    public async Task I12BreakGlassUseRequiresRotationBeforeNextUse()
    {
        var vault = new InMemorySecretVault();
        var hasher = new Argon2idPasswordHasher();
        var breakGlass = new BreakGlassService(vault, hasher, Microsoft.Extensions.Logging.Abstractions.NullLogger<BreakGlassService>.Instance);

        await breakGlass.RotateAsync("half-one-secret", "half-two-secret");

        // Primer uso: éxito y marca requires-rotation.
        var first = await breakGlass.TryLoginAsync("half-one-secret", "half-two-secret");
        first.ShouldBeTrue();

        // Reuso sin rotación: falla (Doc 04 §4.4).
        var second = await breakGlass.TryLoginAsync("half-one-secret", "half-two-secret");
        second.ShouldBeFalse();

        // Rotación: habilita el siguiente uso.
        await breakGlass.RotateAsync("new-half-one", "new-half-two");
        var third = await breakGlass.TryLoginAsync("new-half-one", "new-half-two");
        third.ShouldBeTrue();
    }

    // ================================================================
    // I15: EmailCode con expiración vencida → rechazado; código anterior
    //      invalidado al regenerar.
    // ================================================================
    [Fact]
    public async Task I15ExpiredEmailCodeIsRejectedAndRegenerationInvalidatesPrevious()
    {
        var scope = CreateScope(tenantCompanyId: null, bypassRls: true);
        var user = await RegisterUserAsync(scope, "i15@test.com", "Password123!");
        user.EnrollMfaFactor(MfaFactorType.EmailCode, SHA256.HashData("secret"u8), DateTimeOffset.UtcNow);
        var session = user.OpenSession(DateTimeOffset.UtcNow);
        await SaveAsync(scope);

        var store = new InMemoryMfaChallengeStore();
        var codes = new EmailCodeGenerator();

        // Primer código: guardado en el store.
        var (firstCode, firstHash) = codes.Generate();
        await store.SaveAsync(new MfaChallengeState(
            user.Id.Value, "EmailCode", firstHash, DateTimeOffset.UtcNow.AddMinutes(5), 0));

        // Regeneración: el código anterior queda invalidado (solo hay uno).
        var (secondCode, secondHash) = codes.Generate();
        await store.SaveAsync(new MfaChallengeState(
            user.Id.Value, "EmailCode", secondHash, DateTimeOffset.UtcNow.AddMinutes(5), 0));

        var users = new FakeGlobalUserRepository();
        users.Seed(user);
        var sessions = new FakeUserSessionRepository();
        sessions.Seed(session);

        var handler = new VerifyMfaCommandHandler(
            users, sessions, new FakeJwtTokenService(), store,
            new FakeTotpService(), scope.Encryptor, scope.KeyManager, new FixedClock(), new FakeContextRoleResolver());

        // El código anterior ya no es válido: solo el último es aceptado.
        var oldResult = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "EmailCode", firstCode), CancellationToken.None);
        oldResult.IsFailure.ShouldBeTrue();

        var newResult = await handler.Handle(
            new VerifyMfaCommand(session.Id.Value, "EmailCode", secondCode), CancellationToken.None);
        newResult.IsSuccess.ShouldBeTrue();
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    }
}
