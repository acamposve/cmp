namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Servicio TOTP RFC 6238 (Doc 04 §6.4): HMAC-SHA1, 6 dígitos, paso de 30 s,
/// ventana de tolerancia ±1. La implementación vive en Infrastructure.
/// </summary>
public interface ITotpService
{
    /// <summary>Genera una semilla aleatoria codificada en Base32 (20 bytes).</summary>
    string GenerateSecret();

    /// <summary>Verifica un código TOTP de 6 dígitos contra la semilla (ventana ±1 paso).</summary>
    bool Verify(string secretBase32, string code, DateTimeOffset nowUtc);
}

/// <summary>
/// Generador de códigos MFA por email (Doc 04 §2.3, §6.4): CSPRNG de 6 dígitos,
/// TTL ≤ 5 min, límite de intentos, invalidación del código anterior al generar
/// uno nuevo. En BD solo el hash SHA-256 del código.
/// </summary>
public interface IEmailCodeGenerator
{
    /// <summary>Genera un código de 6 dígitos con CSPRNG y devuelve su hash SHA-256.</summary>
    (string PlainCode, byte[] CodeHash) Generate();
}

/// <summary>
/// Throttle de intentos de login (Doc 04 §6.1: 423/429). Bloqueo temporal tras
/// intentos fallidos consecutivos por identificador (email_hash). Implementación
/// en memoria (Infrastructure); en producción se sustituye por un store distribuido.
/// </summary>
public interface ILoginThrottle
{
    /// <summary>Registra un intento fallido. Devuelve true si al superarse el límite se activa el bloqueo.</summary>
    bool RecordFailure(byte[] emailHash, DateTimeOffset nowUtc);

    /// <summary>True si el identificador está bloqueado temporalmente (423).</summary>
    bool IsLockedOut(byte[] emailHash, DateTimeOffset nowUtc);

    /// <summary>Reinicia el contador tras un login exitoso.</summary>
    void Reset(byte[] emailHash);
}

/// <summary>
/// Almacén de desafíos MFA activos (código EmailCode en curso): hash SHA-256 del
/// código, expiración ≤ 5 min, contador de intentos. Un código nuevo invalida el
/// anterior (Doc 04 §6.4, pruebas U5/U6/I15). Implementación en memoria.
/// </summary>
public interface IMfaChallengeStore
{
    /// <summary>Guarda un desafío nuevo, invalidando el anterior del usuario para el factor.</summary>
    Task SaveAsync(MfaChallengeState challenge, CancellationToken ct = default);

    /// <summary>Obtiene el desafío vigente del usuario para el tipo de factor; null si no existe.</summary>
    Task<MfaChallengeState?> GetAsync(Guid userId, string factorType, CancellationToken ct = default);

    /// <summary>Elimina el desafío (consumido o bloqueado).</summary>
    Task RemoveAsync(Guid userId, string factorType, CancellationToken ct = default);
}

/// <summary>Estado de un desafío MFA (código EmailCode) en curso (Doc 04 §6.4).</summary>
public sealed record MfaChallengeState(
    Guid UserId,
    string FactorType,
    byte[] CodeHash,
    DateTimeOffset ExpiresAtUtc,
    int FailedAttempts);

/// <summary>
/// Política de exigencia MFA por contexto (Doc 04 §3.1, §6.4): CMP Admin exige
/// TOTP o WebAuthn (EmailCode prohibido); las empresas cliente evalúan su política
/// propia (por defecto, MFA opcional en esta wave).
/// </summary>
public interface IMfaPolicy
{
    /// <summary>Factores aceptados para el contexto indicado (vacío = MFA no exigido).</summary>
    IReadOnlyList<string> RequiredFactors(bool isPlatformAdminContext);

    /// <summary>True si el contexto exige MFA fuerte (Totp/WebAuthn) — CMP Admin (Doc 04 §6.4).</summary>
    bool RequiresStrongMfa(bool isPlatformAdmin);
}

/// <summary>
/// Proveedor del cupo de usuarios vigente por empresa (Doc 07 §6.1). Puerto de
/// Identity: el host lo adapta a ISubscriptionsApi.GetUserQuotaLimitAsync cuando
/// el módulo Subscriptions esté implementado; hasta entonces el default es
/// ilimitado (sin bloqueo por cupo).
/// </summary>
public interface IUserQuotaProvider
{
    /// <summary>Límite vigente de usuarios de la empresa; int.MaxValue = sin límite contratado.</summary>
    Task<int> GetUserQuotaLimitAsync(Guid companyId, CancellationToken ct = default);
}
