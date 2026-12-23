namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Servicio de firma asimétrica de JWT (Doc 04 §4.1-§4.2): ES256 (ECDSA P-256)
/// con múltiples claves activas identificadas por <c>kid</c> para rotación sin
/// downtime. La implementación vive en Infrastructure; la aplicación solo conoce
/// este contrato. Los tokens no contienen PII (Doc 04 §4.1).
/// </summary>
public interface IJwtTokenService
{
    /// <summary>
    /// Emite un Access Token contextual (Doc 04 §4.1): claims sub, company_id
    /// (ausente en contexto global de plataforma), membership_id, role, amr, jti,
    /// iss, aud, exp, iat. Duración configurable 5-15 min (defecto 10 min).
    /// </summary>
    ContextualAccessToken IssueContextualToken(ContextualTokenRequest request);

    /// <summary>
    /// Emite el token restringido <c>mfa_enrollment</c> (Doc 04 §3.1): TTL ≤ 5
    /// minutos, un solo propósito (inscribir el factor exigido). No autoriza
    /// ningún otro endpoint.
    /// </summary>
    MfaEnrollmentToken IssueMfaEnrollmentToken(Guid userId, DateTimeOffset nowUtc);

    /// <summary>
    /// W4-T7b: emite el token restringido <c>mfa_challenge</c> (Doc 04 §6.4): TTL
    /// ≤ 5 minutos, ligado a la sesión (claim session_id). Solo autoriza
    /// <c>POST /api/v1/auth/mfa/verify</c> de esa sesión; ningún otro endpoint.
    /// </summary>
    MfaEnrollmentToken IssueMfaChallengeToken(Guid userId, Guid sessionId, DateTimeOffset nowUtc);
}

/// <summary>W4-T7b: valores del claim <c>scope</c> de los tokens restringidos (Doc 04 §3.1, §6.4).</summary>
public static class RestrictedTokenScopes
{
    /// <summary>Inscripción del factor MFA exigido.</summary>
    public const string MfaEnrollment = "mfa_enrollment";

    /// <summary>Verificación del desafío MFA del login.</summary>
    public const string MfaChallenge = "mfa_challenge";

    /// <summary>Conjunto de scopes restringidos: jamás autorizan endpoints de negocio.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        MfaEnrollment,
        MfaChallenge
    };
}

/// <summary>Solicitud de emisión de Access Token contextual (Doc 04 §4.1).</summary>
public sealed record ContextualTokenRequest(
    Guid UserId,
    Guid? CompanyId,
    Guid? MembershipId,
    string Role,
    IReadOnlyList<string> Amr,
    Guid SessionId,
    DateTimeOffset IssuedAtUtc,
    int AccessTokenMinutes = 10);

/// <summary>Access Token contextual emitido (Doc 04 §4.1). Sin PII.</summary>
public sealed record ContextualAccessToken(
    string Token,
    string KeyId,
    DateTimeOffset ExpiresAtUtc);

/// <summary>Token restringido de inscripción MFA (Doc 04 §3.1): TTL ≤ 5 min, un solo propósito.</summary>
public sealed record MfaEnrollmentToken(string Token, DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Proveedor del JSON Web Key Set publicado en <c>/.well-known/jwks.json</c>
/// (Doc 04 §4.2): claves públicas vigentes (activa + anterior hasta expirar los
/// tokens firmados con ella). Los productos validan por <c>kid</c>, nunca asumen
/// clave única (rotación sin downtime).
/// </summary>
public interface IJwksProvider
{
    /// <summary>Serializa el JWKS con las claves públicas vigentes (RFC 7517).</summary>
    Task<string> GetJwksJsonAsync(CancellationToken ct = default);
}

/// <summary>
/// Gestor de claves de firma ES256 (Doc 04 §4.2): rotación sin downtime. La clave
/// nueva se publica en JWKS ANTES de firmar con ella; la anterior permanece
/// publicada hasta que todos los tokens firmados con ella expiren.
/// </summary>
public interface IJwtSigningKeyManager
{
    /// <summary>Garantiza que exista una clave activa (y su predecesora publicada). Idempotente.</summary>
    Task EnsureSigningKeysAsync(CancellationToken ct = default);

    /// <summary>
    /// Rota la clave activa: genera una nueva, la publica en JWKS y retira la
    /// anterior con fecha de retiro ≥ expiración máxima de tokens (15 min + margen).
    /// </summary>
    Task<string> RotateSigningKeyAsync(DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Identificador (kid) de la clave activa de firma.</summary>
    Task<string> GetActiveKeyIdAsync(CancellationToken ct = default);
}
