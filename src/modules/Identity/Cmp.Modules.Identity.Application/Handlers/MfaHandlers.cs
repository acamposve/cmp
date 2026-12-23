using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Verificación de desafío MFA (Doc 04 §6.4): TOTP (RFC 6238), WebAuthn o
/// EmailCode (hash SHA-256, TTL ≤ 5 min, máx. 5 intentos, código nuevo invalida
/// el anterior). Al verificar, emite el access token contextual de la sesión.
/// </summary>
public sealed class VerifyMfaCommandHandler(
    IGlobalUserRepository users,
    IUserSessionRepository sessions,
    IJwtTokenService tokenService,
    IMfaChallengeStore challengeStore,
    ITotpService totp,
    IPiiEncryptor encryptor,
    IUserKeyManager keyManager,
    TimeProvider clock,
    IContextRoleResolver roleResolver) : ICommandHandler<VerifyMfaCommand, ContextTokenResponse>
{
    private const int MaxAttempts = 5;

    public async Task<Result<ContextTokenResponse>> Handle(VerifyMfaCommand command, CancellationToken cancellationToken)
    {
        var session = await sessions.GetByIdAsync(new SessionId(command.SessionId), cancellationToken);
        if (session is null || !session.IsActive)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        // W4-T7b: la sesión debe pertenecer al titular del Bearer (claim sub);
        // un sessionId ajeno responde igual que una sesión inexistente.
        if (command.CallerUserId is { } caller && session.UserId.Value != caller)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        var user = await users.GetByIdAsync(session.UserId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        var factor = user.MfaFactors.FirstOrDefault(f => f.Type.ToString() == command.FactorType);
        if (factor is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Validation("mfa_factor_not_enrolled", "El factor no está enrolado."));
        }

        var challenge = await challengeStore.GetAsync(user.Id.Value, command.FactorType, cancellationToken);
        if (challenge is null)
        {
            return Result.Failure<ContextTokenResponse>(Error.Validation("mfa_challenge_expired", "No hay un desafío MFA vigente."));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (challenge.ExpiresAtUtc <= now)
        {
            await challengeStore.RemoveAsync(user.Id.Value, command.FactorType, cancellationToken);
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("mfa_code_expired", "El código MFA ha expirado."));
        }

        if (challenge.FailedAttempts >= MaxAttempts)
        {
            await challengeStore.RemoveAsync(user.Id.Value, command.FactorType, cancellationToken);
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("mfa_locked", "Demasiados intentos fallidos."));
        }

        var valid = command.FactorType switch
        {
            "Totp" => await VerifyTotpAsync(user.Id.Value, factor, command.Code, cancellationToken),
            "EmailCode" => VerifyEmailCode(challenge, command.Code),
            _ => false
        };

        if (!valid)
        {
            await challengeStore.SaveAsync(challenge with { FailedAttempts = challenge.FailedAttempts + 1 }, cancellationToken);
            return Result.Failure<ContextTokenResponse>(Error.Unauthorized("mfa_code_invalid", "Código MFA incorrecto."));
        }

        await challengeStore.RemoveAsync(user.Id.Value, command.FactorType, cancellationToken);

        var token = tokenService.IssueContextualToken(new ContextualTokenRequest(
            user.Id.Value, null, null,
            ContextRoles.Global(roleResolver, user),
            ["pwd", command.FactorType], session.Id.Value, now, 10));

        return Result.Success(new ContextTokenResponse(token.Token, token.ExpiresAtUtc));
    }

    /// <summary>El secreto TOTP se descifra exclusivamente en memoria (Doc 04 §6.2).</summary>
    private async Task<bool> VerifyTotpAsync(Guid userId, UserMfaFactor factor, string code, CancellationToken ct)
    {
        var key = await keyManager.GetKeyAsync($"uk-{userId:N}", ct);
        var secretBytes = encryptor.Decrypt(factor.SecretCiphertext, key);
        var secret = System.Text.Encoding.UTF8.GetString(secretBytes);
        return totp.Verify(secret, code, clock.GetUtcNow().UtcDateTime);
    }

    private static bool VerifyEmailCode(MfaChallengeState challenge, string code)
        => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)).AsSpan().SequenceEqual(challenge.CodeHash);
}
