using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.PublicApi;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Handler del login (Doc 04 §6.1, §4.1): verifica credenciales Argon2id con
/// rechazo neutro idéntico para credenciales inválidas y cuentas Deactivated
/// (incluidas crypto-shredded, Doc 04 §5.2), bloqueo temporal tras intentos
/// fallidos (423/429), y evalúa la política MFA del contexto objetivo.
/// </summary>
public sealed class LoginCommandHandler(
    IGlobalUserRepository users,
    IUserSessionRepository sessions,
    IRefreshTokenRepository refreshTokens,
    IPasswordHasher hasher,
    IPiiEncryptor encryptor,
    ILoginThrottle throttle,
    IMfaPolicy mfaPolicy,
    IJwtTokenService tokenService,
    IEmailCodeGenerator emailCodeGenerator,
    IMfaChallengeStore challengeStore,
    ICompaniesApi companiesApi,
    TimeProvider clock) : ICommandHandler<LoginCommand, LoginResponse>
{
    private const int AccessTokenMinutes = 10;

    public async Task<Result<LoginResponse>> Handle(LoginCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var emailHash = encryptor.ComputeEmailHash(command.Email);

        // Bloqueo temporal tras intentos fallidos (Doc 04 §6.1: 423/429).
        if (throttle.IsLockedOut(emailHash, now))
        {
            return Result.Failure<LoginResponse>(Error.Unauthorized(
                "account_locked", "Credenciales inválidas o cuenta bloqueada temporalmente."));
        }

        var user = await users.GetByEmailHashAsync(emailHash, cancellationToken);

        // Rechazo neutro: mismo error para credenciales inválidas, cuentas
        // Deactivated y crypto-shredded (anti-enumeración, Doc 04 §5.2).
        if (user is null || user.Status != UserStatus.Active || !VerifyPassword(user, command.Password))
        {
            throttle.RecordFailure(emailHash, now);
            return Result.Failure<LoginResponse>(Error.Unauthorized(
                "invalid_credentials", "Credenciales inválidas o cuenta no disponible."));
        }

        throttle.Reset(emailHash);

        // MFA: si el usuario tiene factores enrolados, exigir verificación.
        var enrolledFactor = user.MfaFactors.FirstOrDefault();
        if (enrolledFactor is not null)
        {
            var factorType = enrolledFactor.Type.ToString();

            // EmailCode prohibido para CMP Admin (Doc 04 §6.4): solo Totp/WebAuthn.
            if (enrolledFactor.Type == MfaFactorType.EmailCode && mfaPolicy.RequiresStrongMfa(IsPlatformAdmin(user)))
            {
                return Result.Failure<LoginResponse>(Error.Forbidden(
                    "mfa_factor_not_allowed", "El factor solicitado no está permitido para este contexto."));
            }

            if (enrolledFactor.Type == MfaFactorType.EmailCode)
            {
                var (plainCode, codeHash) = emailCodeGenerator.Generate();
                await challengeStore.SaveAsync(
                    new MfaChallengeState(user.Id.Value, factorType, codeHash, now.AddMinutes(5), 0), cancellationToken);
            }

            return Result.Success(new LoginResponse(
                Guid.Empty, null, null, null,
                MfaRequired: true,
                MfaChallengeType: factorType,
                MfaEnrollmentToken: null,
                Memberships: []));
        }

        // Sin MFA enrolado: si el contexto exige MFA fuerte, emitir token
        // restringido mfa_enrollment (Doc 04 §3.1, I3).
        if (mfaPolicy.RequiresStrongMfa(IsPlatformAdmin(user)))
        {
            var enrollmentToken = tokenService.IssueMfaEnrollmentToken(user.Id.Value, now);
            return Result.Success(new LoginResponse(
                Guid.Empty, null, null, null,
                MfaRequired: true,
                MfaChallengeType: null,
                MfaEnrollmentToken: enrollmentToken.Token,
                Memberships: []));
        }

        // Sin MFA enrolado: abrir sesión y emitir tokens (contexto global o empresa).
        return await IssueTokensAsync(user, command.CompanyId, now, cancellationToken);
    }

    private bool VerifyPassword(GlobalUser user, string password)
        => hasher.Verify(password, user.PasswordHash.Value);

    /// <summary>Determina si el usuario es administrador de plataforma (Doc 04 §6.4).</summary>
    private static bool IsPlatformAdmin(GlobalUser user)
        => user.Memberships.Count == 0;

    private async Task<Result<LoginResponse>> IssueTokensAsync(
        GlobalUser user, Guid? companyId, DateTimeOffset now, CancellationToken ct)
    {
        var session = user.OpenSession(now);
        await sessions.AddAsync(session, ct);

        var amr = new List<string> { "pwd" };
        string accessToken;
        string refreshToken;
        DateTimeOffset expiresAt;

        if (companyId is { } target)
        {
            var membership = user.Memberships.FirstOrDefault(m => m.CompanyId == target && m.Status == MembershipStatus.Active);
            if (membership is null)
            {
                return Result.Failure<LoginResponse>(Error.Forbidden(
                    "membership_not_active", "No existe una membresía activa en la empresa indicada."));
            }

            var status = await companiesApi.GetStatusAsync(target, ct);
            if (status.Status is "Suspended" or "Deactivated")
            {
                return Result.Failure<LoginResponse>(Error.Forbidden(
                    "company_not_active", "La empresa no está activa."));
            }

            accessToken = tokenService.IssueContextualToken(new ContextualTokenRequest(
                user.Id.Value, target, membership.Id.Value, membership.Status.ToString(), amr, session.Id.Value, now, AccessTokenMinutes)).Token;
            refreshToken = await IssueRefreshTokenAsync(user.Id, session.Id, now, ct);
            expiresAt = now.AddMinutes(AccessTokenMinutes);
        }
        else
        {
            accessToken = tokenService.IssueContextualToken(new ContextualTokenRequest(
                user.Id.Value, null, null, "PlatformUser", amr, session.Id.Value, now, AccessTokenMinutes)).Token;
            refreshToken = await IssueRefreshTokenAsync(user.Id, session.Id, now, ct);
            expiresAt = now.AddMinutes(AccessTokenMinutes);
        }

        var memberships = user.Memberships
            .Where(m => m.Status == MembershipStatus.Active)
            .Select(m => new MembershipOption(m.CompanyId, m.Id.Value, m.Status.ToString()))
            .ToList();

        return Result.Success(new LoginResponse(
            session.Id.Value, accessToken, refreshToken, expiresAt,
            MfaRequired: false, MfaChallengeType: null, MfaEnrollmentToken: null, Memberships: memberships));
    }

    private async Task<string> IssueRefreshTokenAsync(UserId userId, SessionId sessionId, DateTimeOffset now, CancellationToken ct)
    {
        var opaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));
        await refreshTokens.AddAsync(new RefreshToken(SessionId.New(), sessionId, userId, hash, now.AddDays(14)), ct);
        return opaque;
    }
}
