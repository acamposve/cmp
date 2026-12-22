using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application;

/// <summary>Repositorio del agregado GlobalUser (Doc 01 §4.1).</summary>
public interface IGlobalUserRepository
{
    Task<GlobalUser?> GetByIdAsync(UserId id, CancellationToken ct = default);

    /// <summary>Búsqueda por email_hash (HMAC): nunca por email en claro (Doc 04 §2.2).</summary>
    Task<GlobalUser?> GetByEmailHashAsync(byte[] emailHash, CancellationToken ct = default);

    /// <summary>Miembros activos de la empresa (cupo de usuarios, Doc 04 §5.1).</summary>
    Task<int> CountActiveMembersAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Miembros activos de la empresa con su usuario (para resolver
    /// destinatarios de notificaciones, Doc 15 §5.1). Solo lectura.</summary>
    Task<IReadOnlyList<CompanyMembership>> ListActiveMembersAsync(Guid companyId, CancellationToken ct = default);

    /// <summary>Contadores globales de usuarios para el dashboard (Doc 15 §5.2):
    /// totales y activos. Solo lectura, sin PII (contadores enteros).</summary>
    Task<(int Total, int Active)> CountUsersAsync(CancellationToken ct = default);

    Task<bool> ExistsByEmailHashAsync(byte[] emailHash, CancellationToken ct = default);

    Task AddAsync(GlobalUser user, CancellationToken ct = default);

    Task UpdateAsync(GlobalUser user, CancellationToken ct = default);
}

/// <summary>Repositorio del agregado Invitation (Doc 04 §5.1).</summary>
public interface IInvitationRepository
{
    Task<Invitation?> GetByIdAsync(InvitationId id, CancellationToken ct = default);

    Task<Invitation?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default);

    /// <summary>Verifica la regla ux_invitations_pending: una sola Pending por email y empresa.</summary>
    Task<bool> HasPendingInvitationAsync(Guid companyId, byte[] emailHash, CancellationToken ct = default);

    /// <summary>Invitaciones Pending vigentes de la empresa (cupo de usuarios, Doc 04 §5.1).</summary>
    Task<int> CountPendingAsync(Guid companyId, CancellationToken ct = default);

    Task AddAsync(Invitation invitation, CancellationToken ct = default);

    Task UpdateAsync(Invitation invitation, CancellationToken ct = default);
}

/// <summary>Repositorio de Refresh Tokens de un solo uso (Doc 04 §3.3).</summary>
public interface IRefreshTokenRepository
{
    /// <summary>Búsqueda por hash SHA-256 del token opaco (en BD nunca viaja en claro).</summary>
    Task<RefreshToken?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default);

    Task AddAsync(RefreshToken token, CancellationToken ct = default);

    Task UpdateAsync(RefreshToken token, CancellationToken ct = default);

    /// <summary>Revoca todos los tokens de la sesión (detección de robo, Doc 04 §3.3).</summary>
    Task RevokeAllBySessionAsync(SessionId sessionId, DateTimeOffset occurredAtUtc, CancellationToken ct = default);
}

/// <summary>Repositorio de sesiones base globales (Doc 04 §4.3).</summary>
public interface IUserSessionRepository
{
    Task<UserSession?> GetByIdAsync(SessionId id, CancellationToken ct = default);

    Task<IReadOnlyList<UserSession>> GetActiveByUserAsync(UserId userId, CancellationToken ct = default);

    Task AddAsync(UserSession session, CancellationToken ct = default);

    Task UpdateAsync(UserSession session, CancellationToken ct = default);
}

/// <summary>Repositorio de tokens de recuperación de contraseña (Doc 04 §5.2).</summary>
public interface IPasswordRecoveryTokenRepository
{
    Task<PasswordRecoveryToken?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default);

    Task AddAsync(PasswordRecoveryToken token, CancellationToken ct = default);

    Task UpdateAsync(PasswordRecoveryToken token, CancellationToken ct = default);
}
