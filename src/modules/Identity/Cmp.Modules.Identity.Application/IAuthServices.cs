using Cmp.Modules.Identity.Domain;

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
/// W4-T7b: resolución del claim <c>role</c> del JWT (Doc 04 §4.1, Doc 05 §3).
/// El rol de plataforma (CMP Admin Full/Operational, Privacy Administrator)
/// proviene EXCLUSIVAMENTE de un directorio administrado por operaciones
/// (fail-closed: vacío = nadie es administrador de plataforma); jamás se deduce
/// de la ausencia de membresías, porque el registro de usuarios es anónimo.
/// </summary>
public interface IContextRoleResolver
{
    /// <summary>Rol de plataforma del usuario o null si no es administrador de plataforma.</summary>
    string? ResolvePlatformRole(GlobalUser user);

    /// <summary>Rol asignado a la membresía en la empresa; el rol neutro si no hay asignación.</summary>
    Task<string> ResolveMembershipRoleAsync(Guid membershipId, Guid companyId, CancellationToken ct = default);
}

/// <summary>W4-T7b: roles del claim <c>role</c> para el contexto global (sin empresa).</summary>
public static class ContextRoles
{
    /// <summary>
    /// Rol neutro de mínimo privilegio (rol estándar Viewer, Doc 05 §3.2): se usa
    /// en el contexto global de un usuario que no es administrador de plataforma
    /// y en membresías sin asignación vigente. Nunca activa IsPlatformAdmin.
    /// </summary>
    public const string LeastPrivilege = "Viewer";

    /// <summary>Rol del contexto global: el de plataforma si existe; si no, el neutro.</summary>
    public static string Global(IContextRoleResolver resolver, GlobalUser user)
        => resolver.ResolvePlatformRole(user) ?? LeastPrivilege;
}

/// <summary>
/// W4-T7b: almacén de inscripciones TOTP pendientes (Doc 04 §6.4). La semilla se
/// genera UNA vez en la primera fase (sin código) y se conserva cifrada hasta la
/// confirmación; antes se regeneraba en cada llamada y el código del usuario
/// jamás verificaba contra la semilla mostrada en el QR.
/// </summary>
public interface IPendingMfaEnrollmentStore
{
    /// <summary>Guarda (o reemplaza) la semilla TOTP pendiente del usuario.</summary>
    Task SaveAsync(Guid userId, string secretBase32, DateTimeOffset expiresAtUtc, CancellationToken ct = default);

    /// <summary>Obtiene la semilla pendiente; null si no existe o expiró respecto de <paramref name="nowUtc"/>.</summary>
    Task<string?> GetAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken ct = default);

    /// <summary>Elimina la inscripción pendiente (confirmada o expirada).</summary>
    Task RemoveAsync(Guid userId, CancellationToken ct = default);
}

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
