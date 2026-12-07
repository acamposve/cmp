using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Token opaco de recuperación de contraseña de un solo uso (Doc 04 §5.2): en BD
/// solo el hash SHA-256 del token opaco; TTL corto (15 min); un solo uso. Al
/// completar el restablecimiento se revocan todas las sesiones activas del usuario.
/// </summary>
public sealed class PasswordRecoveryToken : Entity<PasswordRecoveryTokenId>
{
    public UserId UserId { get; private set; }

    /// <summary>SHA-256 del token opaco; en BD nunca viaja el token en claro (Doc 04 §2.3).</summary>
    public byte[] TokenHash { get; private set; } = null!;

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private PasswordRecoveryToken()
        : base(default)
    {
        UserId = default;
        TokenHash = [];
    }

    public PasswordRecoveryToken(PasswordRecoveryTokenId id, UserId userId, byte[] tokenHash, DateTimeOffset expiresAt)
        : base(id)
    {
        if (tokenHash.Length != 32)
        {
            throw new ArgumentException("El hash del token de recuperación debe ser SHA-256 (32 bytes).", nameof(tokenHash));
        }

        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
    }

    public static PasswordRecoveryToken Create(UserId userId, byte[] tokenHash, DateTimeOffset nowUtc)
    {
        if (tokenHash.Length != 32)
        {
            throw new ArgumentException("El hash del token de recuperación debe ser SHA-256 (32 bytes).", nameof(tokenHash));
        }

        // TTL corto (Doc 04 §5.2): 15 minutos.
        return new PasswordRecoveryToken(new PasswordRecoveryTokenId(Guid.CreateVersion7()), userId, tokenHash, nowUtc.AddMinutes(15));
    }

    public bool IsExpired(DateTimeOffset nowUtc) => nowUtc >= ExpiresAt;

    public bool IsUsable(DateTimeOffset nowUtc) => UsedAt is null && !IsExpired(nowUtc);

    /// <summary>Marca el token como consumido (un solo uso, Doc 04 §5.2).</summary>
    public void MarkUsed(DateTimeOffset occurredAtUtc)
    {
        if (UsedAt is not null)
        {
            throw new InvalidOperationException("El token de recuperación ya fue utilizado (un solo uso).");
        }

        UsedAt = occurredAtUtc;
    }
}
