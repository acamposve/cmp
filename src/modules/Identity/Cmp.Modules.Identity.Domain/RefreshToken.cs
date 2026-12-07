using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Refresh Token opaco de un solo uso (Doc 04 §3.3). En BD solo se guarda el hash
/// SHA-256 del token opaco de 256 bits. Cada token es de un solo uso: al usarse se
/// marca rotado y se emite uno nuevo en la misma familia (session_id). La
/// reutilización de un token rotado revoca TODA la sesión (detección de robo).
/// </summary>
public sealed class RefreshToken : Entity<SessionId>
{
    /// <summary>Sesión (familia) a la que pertenece el token.</summary>
    public SessionId SessionId { get; private set; }

    public UserId UserId { get; private set; }

    /// <summary>SHA-256 del token opaco; en BD nunca viaja el token en claro (Doc 04 §2.3).</summary>
    public byte[] TokenHash { get; private set; } = null!;

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? RotatedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Crea un refresh token de un solo uso para la sesión indicada (Doc 04 §3.3).</summary>
    public RefreshToken(SessionId id, SessionId sessionId, UserId userId, byte[] tokenHash, DateTimeOffset expiresAt)
        : base(id)
    {
        if (tokenHash.Length != 32)
        {
            throw new ArgumentException("El hash del refresh token debe ser SHA-256 (32 bytes).", nameof(tokenHash));
        }

        SessionId = sessionId;
        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
    }

    public bool IsExpired(DateTimeOffset nowUtc) => nowUtc >= ExpiresAt;

    public bool IsUsable(DateTimeOffset nowUtc) => RotatedAt is null && RevokedAt is null && !IsExpired(nowUtc);

    /// <summary>Marca el token como rotado (uso único, Doc 04 §3.3).</summary>
    public void MarkRotated(DateTimeOffset occurredAtUtc)
    {
        if (RotatedAt is not null)
        {
            throw new InvalidOperationException(
                "El refresh token ya fue rotado: su reutilización indica robo de credenciales (Doc 04 §3.3).");
        }

        RotatedAt = occurredAtUtc;
    }

    /// <summary>Revoca el token (detección de robo revoca toda la sesión, Doc 04 §3.3).</summary>
    public void Revoke(DateTimeOffset occurredAtUtc)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokedAt = occurredAtUtc;
    }
}
