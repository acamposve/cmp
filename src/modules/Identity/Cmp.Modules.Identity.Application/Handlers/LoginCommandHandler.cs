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
    IContextRoleResolver roleResolver,
    TimeProvider clock) : ICommandHandler<LoginCommand, LoginResponse>
{
    private const int AccessTokenMinutes = 10;

    public async Task<Result<LoginResponse>> Handle(LoginCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // W4-T7b: mismo normalizado que el registro (EmailAddress, Doc 04 §2.2);
        // antes un identificador con mayúsculas no coincidía con el email_hash.
        var emailHash = encryptor.ComputeEmailHash(command.Email.Trim().ToLowerInvariant());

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
            else
            {
                // W4-T7b: el desafío TOTP/WebAuthn también se registra (TTL 5 min,
                // límite de intentos). Antes solo EmailCode lo hacía y /mfa/verify
                // respondía siempre mfa_challenge_expired para TOTP.
                await challengeStore.SaveAsync(
                    new MfaChallengeState(user.Id.Value, factorType, [], now.AddMinutes(5), 0), cancellationToken);
            }

            // W4-T7b: la sesión se abre y persiste ANTES del desafío (Doc 04 §6.4):
            // el sessionId devuelto es el que usa /mfa/verify, select-context y
            // logout. Antes se devolvía Guid.Empty y la sesión nunca se persistía,
            // por lo que el desafío MFA no podía completarse de punta a punta.
            var challengeSession = user.OpenSession(now);
            await sessions.AddAsync(challengeSession, cancellationToken);
            var challengeToken = tokenService.IssueMfaChallengeToken(user.Id.Value, challengeSession.Id.Value, now);

            return Result.Success(new LoginResponse(
                challengeSession.Id.Value, null, null, null,
                MfaRequired: true,
                MfaChallengeType: factorType,
                MfaEnrollmentToken: null,
                // W4-T7b: la SPA necesita las membresías para seleccionar empresa
                // tras verificar el desafío (no hay otro endpoint que las liste).
                Memberships: await BuildMembershipOptionsAsync(user, cancellationToken),
                MfaChallengeToken: challengeToken.Token));
        }

        // Sin MFA enrolado: si el contexto exige MFA fuerte, emitir token
        // restringido mfa_enrollment (Doc 04 §3.1, I3).
        if (mfaPolicy.RequiresStrongMfa(IsPlatformAdmin(user)))
        {
            var enrollmentToken = tokenService.IssueMfaEnrollmentToken(user.Id.Value, now);

            // W4-T7b: la sesión también se abre aquí; el enrolamiento guiado
            // (E2E-3) necesita un sessionId real para verificar el TOTP después.
            var enrollmentSession = user.OpenSession(now);
            await sessions.AddAsync(enrollmentSession, cancellationToken);

            return Result.Success(new LoginResponse(
                enrollmentSession.Id.Value, null, null, null,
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

    /// <summary>
    /// Determina si el usuario es administrador de plataforma (Doc 04 §6.4).
    /// W4-T7b: lo decide el directorio de administradores de plataforma
    /// (fail-closed); antes "sin membresías" bastaba, lo que convertía a
    /// cualquier usuario auto-registrado en CMP Admin Full.
    /// </summary>
    private bool IsPlatformAdmin(GlobalUser user)
        => roleResolver.ResolvePlatformRole(user) is not null;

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
                user.Id.Value, target, membership.Id.Value,
                await roleResolver.ResolveMembershipRoleAsync(membership.Id.Value, target, ct), amr, session.Id.Value, now, AccessTokenMinutes)).Token;
            refreshToken = await IssueRefreshTokenAsync(user.Id, session.Id, now, ct);
            expiresAt = now.AddMinutes(AccessTokenMinutes);
        }
        else
        {
            accessToken = tokenService.IssueContextualToken(new ContextualTokenRequest(
                user.Id.Value, null, null, ContextRoles.Global(roleResolver, user), amr, session.Id.Value, now, AccessTokenMinutes)).Token;
            refreshToken = await IssueRefreshTokenAsync(user.Id, session.Id, now, ct);
            expiresAt = now.AddMinutes(AccessTokenMinutes);
        }

        var memberships = await BuildMembershipOptionsAsync(user, ct);

        return Result.Success(new LoginResponse(
            session.Id.Value, accessToken, refreshToken, expiresAt,
            MfaRequired: false, MfaChallengeType: null, MfaEnrollmentToken: null, Memberships: memberships));
    }

    /// <summary>
    /// W4-T7b: membresías activas con su rol real (MembershipOption.role, Doc 04
    /// §4.2). Antes se enviaba el estado de la membresía ("Active") como rol.
    /// </summary>
    private async Task<IReadOnlyList<MembershipOption>> BuildMembershipOptionsAsync(GlobalUser user, CancellationToken ct)
    {
        var options = new List<MembershipOption>();
        foreach (var membership in user.Memberships.Where(m => m.Status == MembershipStatus.Active))
        {
            var role = await roleResolver.ResolveMembershipRoleAsync(membership.Id.Value, membership.CompanyId, ct);
            options.Add(new MembershipOption(membership.CompanyId, membership.Id.Value, role));
        }

        return options;
    }

    private async Task<string> IssueRefreshTokenAsync(UserId userId, SessionId sessionId, DateTimeOffset now, CancellationToken ct)
    {
        var opaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));
        await refreshTokens.AddAsync(new RefreshToken(SessionId.New(), sessionId, userId, hash, now.AddDays(14)), ct);
        return opaque;
    }
}
