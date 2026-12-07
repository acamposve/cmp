using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application;

/// <summary>Repositorio del agregado GlobalUser (Doc 01 §4.1).</summary>
public interface IGlobalUserRepository
{
    Task<GlobalUser?> GetByIdAsync(UserId id, CancellationToken ct = default);

    /// <summary>Búsqueda por email_hash (HMAC): nunca por email en claro (Doc 04 §2.2).</summary>
    Task<GlobalUser?> GetByEmailHashAsync(byte[] emailHash, CancellationToken ct = default);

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

    Task AddAsync(Invitation invitation, CancellationToken ct = default);
}
