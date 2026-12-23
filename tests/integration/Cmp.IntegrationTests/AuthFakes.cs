using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;

namespace Cmp.IntegrationTests;

/// <summary>
/// Fakes en memoria para las pruebas de integración de autenticación (Doc 04 §6.2):
/// sustituyen a NSubstitute (no disponible en el proyecto de integración).
/// </summary>
public sealed class FakeGlobalUserRepository : IGlobalUserRepository
{
    private readonly Dictionary<Guid, GlobalUser> _users = [];

    public void Seed(GlobalUser user) => _users[user.Id.Value] = user;

    public Task<GlobalUser?> GetByIdAsync(UserId id, CancellationToken ct = default)
        => Task.FromResult(_users.GetValueOrDefault(id.Value));

    public Task<GlobalUser?> GetByEmailHashAsync(byte[] emailHash, CancellationToken ct = default)
        => Task.FromResult(_users.Values.FirstOrDefault(u => u.EmailHash.SequenceEqual(emailHash)));

    public Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult(0);

    public Task<IReadOnlyList<CompanyMembership>> ListActiveMembersAsync(Guid companyId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<CompanyMembership>>([]);

    public Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default) => Task.FromResult((0, 0));

    public Task<bool> ExistsByEmailHashAsync(byte[] emailHash, CancellationToken ct = default)
        => Task.FromResult(_users.Values.Any(u => u.EmailHash.SequenceEqual(emailHash)));

    public Task AddAsync(GlobalUser user, CancellationToken ct = default)
    {
        _users[user.Id.Value] = user;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(GlobalUser user, CancellationToken ct = default)
    {
        _users[user.Id.Value] = user;
        return Task.CompletedTask;
    }
}

public sealed class FakeUserSessionRepository : IUserSessionRepository
{
    private readonly Dictionary<Guid, UserSession> _sessions = [];

    public void Seed(UserSession session) => _sessions[session.Id.Value] = session;

    public Task<UserSession?> GetByIdAsync(SessionId id, CancellationToken ct = default)
        => Task.FromResult(_sessions.GetValueOrDefault(id.Value));

    public Task<IReadOnlyList<UserSession>> GetActiveByUserAsync(UserId userId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<UserSession>>(_sessions.Values
            .Where(s => s.UserId == userId && s.IsActive).ToList());

    public Task AddAsync(UserSession session, CancellationToken ct = default)
    {
        _sessions[session.Id.Value] = session;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(UserSession session, CancellationToken ct = default)
    {
        _sessions[session.Id.Value] = session;
        return Task.CompletedTask;
    }
}

public sealed class FakeRefreshTokenRepository : IRefreshTokenRepository
{
    private readonly Dictionary<string, RefreshToken> _tokens = [];

    private static string Key(byte[] tokenHash) => Convert.ToHexString(tokenHash);

    public void Seed(RefreshToken token) => _tokens[Convert.ToHexString(token.TokenHash)] = token;

    public Task<RefreshToken?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
        => Task.FromResult(_tokens.GetValueOrDefault(Convert.ToHexString(tokenHash)));

    public Task AddAsync(RefreshToken token, CancellationToken ct = default)
    {
        _tokens[Convert.ToHexString(token.TokenHash)] = token;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(RefreshToken token, CancellationToken ct = default)
    {
        _tokens[Convert.ToHexString(token.TokenHash)] = token;
        return Task.CompletedTask;
    }

    public Task RevokeAllBySessionAsync(SessionId sessionId, DateTimeOffset occurredAtUtc, CancellationToken ct = default)
        => Task.CompletedTask;
}

public sealed class FakePasswordRecoveryTokenRepository : IPasswordRecoveryTokenRepository
{
    private readonly Dictionary<Guid, PasswordRecoveryToken> _tokens = [];

    public void Seed(PasswordRecoveryToken token) => _tokens[token.Id.Value] = token;

    public Task<PasswordRecoveryToken?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
        => Task.FromResult(_tokens.Values.FirstOrDefault(t => t.TokenHash.SequenceEqual(tokenHash)));

    public Task AddAsync(PasswordRecoveryToken token, CancellationToken ct = default)
    {
        _tokens[token.Id.Value] = token;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(PasswordRecoveryToken token, CancellationToken ct = default)
    {
        _tokens[token.Id.Value] = token;
        return Task.CompletedTask;
    }
}

public sealed class FakeCompaniesApi : ICompaniesApi
{
    private readonly Dictionary<Guid, string> _statuses = [];

    public void SetStatus(Guid companyId, string status) => _statuses[companyId] = status;

    public Task<CompanySummaryDto?> GetByIdAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult<CompanySummaryDto?>(null);

    public Task<CompanyStatusDto> GetStatusAsync(Guid companyId, CancellationToken ct = default)
        => Task.FromResult(new CompanyStatusDto(companyId, _statuses.GetValueOrDefault(companyId, "Active")));

    public Task<bool> ExistsAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult(_statuses.ContainsKey(companyId));

    public Task<IReadOnlyList<CompanySummaryDto>> GetByIdsAsync(IEnumerable<Guid> companyIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<CompanySummaryDto>>([]);

    public Task<IReadOnlyList<CompanySummaryDto>> ListActiveOrSuspendedAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<CompanySummaryDto>>([]);
}

public sealed class FakePasswordHasher : IPasswordHasher
{
    public string Hash(string password) => "$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA";

    public bool Verify(string password, string phcHash) => true;
}

public sealed class FakeJwtTokenService : IJwtTokenService
{
    public ContextualAccessToken IssueContextualToken(ContextualTokenRequest request)
        => new("fake-jwt", "fake-kid", request.IssuedAtUtc.AddMinutes(request.AccessTokenMinutes));

    public MfaEnrollmentToken IssueMfaEnrollmentToken(Guid userId, DateTimeOffset nowUtc)
        => new("fake-mfa-token", nowUtc.AddMinutes(5));

    public MfaEnrollmentToken IssueMfaChallengeToken(Guid userId, Guid sessionId, DateTimeOffset nowUtc)
        => new("fake-mfa-challenge-token", nowUtc.AddMinutes(5));
}

public sealed class FakeTotpService : ITotpService
{
    public string GenerateSecret() => "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";

    public bool Verify(string secretBase32, string code, DateTimeOffset nowUtc) => code == "123456";
}

/// <summary>W4-T7b: doble del resolutor del claim role (directorio de plataforma + Authorization).</summary>
public sealed class FakeContextRoleResolver(string? platformRole = null, string membershipRole = "Company Administrator")
    : IContextRoleResolver
{
    public string? ResolvePlatformRole(GlobalUser user) => platformRole;

    public Task<string> ResolveMembershipRoleAsync(Guid membershipId, Guid companyId, CancellationToken ct = default)
        => Task.FromResult(membershipRole);
}
