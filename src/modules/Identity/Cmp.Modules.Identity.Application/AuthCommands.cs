using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Identity.Application;

/// <summary>Comando de login (Doc 04 §6.1): credenciales + contexto opcional.</summary>
public sealed record LoginCommand(string Email, string Password, Guid? CompanyId) : ICommand<LoginResponse>;

/// <summary>Respuesta de login (Doc 04 §4.1): tokens o desafío MFA pendiente.</summary>
public sealed record LoginResponse(
    Guid SessionId,
    string? AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAtUtc,
    bool MfaRequired,
    string? MfaChallengeType,
    string? MfaEnrollmentToken,
    IReadOnlyList<MembershipOption> Memberships,
    // W4-T7b: token restringido mfa_challenge (TTL ≤ 5 min, ligado a la sesión)
    // con el que la SPA llama a /mfa/verify; el contrato exige Bearer en esa
    // operación y el desafío no emite access token hasta verificar.
    string? MfaChallengeToken = null);

/// <summary>Membresía activa disponible para selección de contexto (Doc 04 §4.2).</summary>
public sealed record MembershipOption(Guid CompanyId, Guid MembershipId, string Role);

/// <summary>Selección de contexto de empresa (Doc 04 §4.2).</summary>
/// <param name="CallerUserId">W4-T7b: claim sub del Bearer; la sesión debe pertenecer al llamante.</param>
public sealed record SelectContextCommand(Guid SessionId, Guid CompanyId, Guid? CallerUserId = null) : ICommand<ContextTokenResponse>;

/// <summary>Cambio de contexto sin reautenticación (Doc 04 §4.2).</summary>
/// <param name="CallerUserId">W4-T7b: claim sub del Bearer; la sesión debe pertenecer al llamante.</param>
public sealed record SwitchContextCommand(Guid SessionId, Guid CompanyId, Guid? CallerUserId = null) : ICommand<ContextTokenResponse>;

/// <summary>Access token contextual emitido (Doc 04 §4.1).</summary>
public sealed record ContextTokenResponse(string AccessToken, DateTimeOffset ExpiresAtUtc);

/// <summary>Verificación de desafío MFA (Doc 04 §6.4).</summary>
/// <param name="CallerUserId">W4-T7b: claim sub del Bearer (token mfa_challenge o de sesión); la sesión debe pertenecer al llamante.</param>
public sealed record VerifyMfaCommand(Guid SessionId, string FactorType, string Code, Guid? CallerUserId = null) : ICommand<ContextTokenResponse>;

/// <summary>Inscripción de factor MFA (Doc 04 §3.1): requiere token mfa_enrollment.</summary>
public sealed record EnrollMfaCommand(
    Guid UserId,
    string FactorType,
    string? TotpCode,
    string? WebAuthnAttestation,
    string? EmailCode) : ICommand<EnrollMfaResponse>;

/// <summary>Respuesta de inscripción MFA (Doc 04 §3.1).</summary>
public sealed record EnrollMfaResponse(string? TotpSecretBase32, bool Enrolled);

/// <summary>Rotación de refresh token (Doc 04 §3.3).</summary>
public sealed record RefreshTokenCommand(string RefreshToken) : ICommand<RefreshResponse>;

/// <summary>Nuevo par de tokens tras rotación (Doc 04 §3.3).</summary>
public sealed record RefreshResponse(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAtUtc);

/// <summary>Cierre de sesión (Doc 04 §4.3).</summary>
/// <param name="CallerUserId">W4-T7b: claim sub del Bearer; solo se cierra una sesión propia.</param>
public sealed record LogoutCommand(Guid SessionId, Guid? CallerUserId = null) : ICommand;

/// <summary>Recuperación de contraseña (Doc 04 §5.2): respuesta neutra 202.</summary>
public sealed record PasswordRecoveryCommand(string Email) : ICommand;

/// <summary>Restablecimiento de contraseña (Doc 04 §5.2): revoca todas las sesiones.</summary>
public sealed record ResetPasswordCommand(string Token, string NewPassword) : ICommand;

/// <summary>Login de emergencia break-glass (Doc 04 §4.4): secreto dual en memoria.</summary>
public sealed record BreakGlassLoginCommand(string SecretHalf1, string SecretHalf2) : ICommand<BreakGlassResponse>;

/// <summary>Respuesta del login break-glass (Doc 04 §4.4).</summary>
public sealed record BreakGlassResponse(bool Success, string? AccessToken, string? RefreshToken);
