using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using Cmp.Modules.Identity.Application;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Throttle de login en memoria (Doc 04 §6.1): bloqueo temporal de 15 minutos
/// tras 5 intentos fallidos consecutivos por identificador (email_hash). En
/// producción se sustituye por un store distribuido (Redis).
/// </summary>
public sealed class InMemoryLoginThrottle : ILoginThrottle
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(15);

    private sealed record Entry(int Failures, DateTimeOffset LockedOutUntil);

    private readonly ConcurrentDictionary<string, Entry> entries = new();

    public bool RecordFailure(byte[] emailHash, DateTimeOffset nowUtc)
    {
        var key = Convert.ToHexString(emailHash);
        var current = entries.GetValueOrDefault(key, new Entry(0, DateTimeOffset.MinValue));
        var failures = current.LockedOutUntil > nowUtc ? current.Failures : current.Failures + 1;
        var lockedUntil = failures >= MaxFailures ? nowUtc.Add(LockoutWindow) : DateTimeOffset.MinValue;
        entries[key] = new Entry(failures, lockedUntil);
        return failures >= MaxFailures;
    }

    public bool IsLockedOut(byte[] emailHash, DateTimeOffset nowUtc)
    {
        var entry = entries.GetValueOrDefault(Convert.ToHexString(emailHash));
        return entry is not null && entry.LockedOutUntil > nowUtc;
    }

    public void Reset(byte[] emailHash)
        => entries.TryRemove(Convert.ToHexString(emailHash), out _);
}

/// <summary>
/// Almacén en memoria de desafíos MFA (código EmailCode en curso, Doc 04 §6.4):
/// hash SHA-256 del código, TTL ≤ 5 min, contador de intentos. Un código nuevo
/// invalida el anterior (pruebas U5/U6/I15).
/// </summary>
public sealed class InMemoryMfaChallengeStore : IMfaChallengeStore
{
    private readonly ConcurrentDictionary<string, MfaChallengeState> challenges = new();

    public Task SaveAsync(MfaChallengeState challenge, CancellationToken ct = default)
    {
        challenges[Key(challenge.UserId, challenge.FactorType)] = challenge;
        return Task.CompletedTask;
    }

    public Task<MfaChallengeState?> GetAsync(Guid userId, string factorType, CancellationToken ct = default)
        => Task.FromResult(challenges.GetValueOrDefault(Key(userId, factorType)));

    public Task RemoveAsync(Guid userId, string factorType, CancellationToken ct = default)
    {
        challenges.TryRemove(Key(userId, factorType), out _);
        return Task.CompletedTask;
    }

    private static string Key(Guid userId, string factorType) => $"{factorType}:{userId}";
}

/// <summary>
/// W4-T7b: almacén en memoria de inscripciones TOTP pendientes (Doc 04 §6.4).
/// Conserva la semilla generada en la primera fase hasta la confirmación (TTL
/// 10 min). En producción multi-instancia se sustituye por un store distribuido.
/// </summary>
public sealed class InMemoryPendingMfaEnrollmentStore : IPendingMfaEnrollmentStore
{
    private sealed record PendingSecret(string SecretBase32, DateTimeOffset ExpiresAtUtc);

    private readonly ConcurrentDictionary<Guid, PendingSecret> pending = new();

    public Task SaveAsync(Guid userId, string secretBase32, DateTimeOffset expiresAtUtc, CancellationToken ct = default)
    {
        pending[userId] = new PendingSecret(secretBase32, expiresAtUtc);
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var entry = pending.GetValueOrDefault(userId);
        return Task.FromResult(entry is not null && entry.ExpiresAtUtc > nowUtc
            ? entry.SecretBase32
            : null);
    }

    public Task RemoveAsync(Guid userId, CancellationToken ct = default)
    {
        pending.TryRemove(userId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Generador de códigos EmailCode (Doc 04 §2.3): CSPRNG de 6 dígitos; en BD solo
/// el hash SHA-256 del código. TTL ≤ 5 min y límite de intentos los gestiona el
/// IMfaChallengeStore junto con el handler.
/// </summary>
public sealed class EmailCodeGenerator : IEmailCodeGenerator
{
    public (string PlainCode, byte[] CodeHash) Generate()
    {
        // CSPRNG de 6 dígitos (Doc 04 §6.4): sin módulo sesgado.
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code));
        return (code, hash);
    }
}

/// <summary>
/// Política MFA por defecto (Doc 04 §3.1, §6.4): el contexto de plataforma (CMP
/// Admin) exige MFA fuerte — TOTP o WebAuthn, EmailCode prohibido; las empresas
/// cliente no exigen MFA en esta wave (política configurable más adelante).
/// </summary>
public sealed class DefaultMfaPolicy : IMfaPolicy
{
    public IReadOnlyList<string> RequiredFactors(bool isPlatformAdminContext)
        => isPlatformAdminContext ? ["Totp", "WebAuthn"] : [];

    public bool RequiresStrongMfa(bool isPlatformAdmin) => isPlatformAdmin;
}

/// <summary>
/// Cupo de usuarios por defecto: ilimitado (Doc 07 §6.1). Cuando el módulo
/// Subscriptions esté implementado, el host adapta ISubscriptionsApi a este
/// puerto; hasta entonces no se bloquea por cupo.
/// </summary>
public sealed class UnlimitedUserQuotaProvider : IUserQuotaProvider
{
    public Task<int> GetUserQuotaLimitAsync(Guid companyId, CancellationToken ct = default)
        => Task.FromResult(int.MaxValue);
}
