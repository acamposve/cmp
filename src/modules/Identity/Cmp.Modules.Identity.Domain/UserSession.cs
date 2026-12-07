using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Identity.Domain;

/// <summary>
/// Sesión base global del usuario (Doc 04 §4.3). Pertenece al GlobalUser y puede
/// abarcar múltiples contextos de empresa mediante intercambio de contexto. La
/// desactivación de la cuenta o el robo de refresh tokens la revocan por completo.
/// </summary>
public sealed class UserSession : Entity<SessionId>
{
    public UserId UserId { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Constructor sin parámetros para materialización de EF Core.</summary>
    private UserSession()
        : base(default)
    {
        UserId = default;
    }

    internal UserSession(SessionId id, UserId userId, DateTimeOffset openedAtUtc)
        : base(id)
    {
        UserId = userId;
        OpenedAt = openedAtUtc;
    }

    public bool IsActive => RevokedAt is null;

    /// <summary>Revoca la sesión (logout, desactivación, detección de robo, Doc 04 §3.3).</summary>
    public void Revoke(DateTimeOffset occurredAtUtc)
    {
        if (RevokedAt is not null)
        {
            return;
        }

        RevokedAt = occurredAtUtc;
    }
}
