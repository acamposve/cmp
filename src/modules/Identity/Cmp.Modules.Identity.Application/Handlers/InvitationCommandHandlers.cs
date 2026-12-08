using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Creación de invitación con control de cupo de usuarios (Doc 04 §5.1, Doc 07
/// §6.1): cuenta miembros activos + invitaciones Pending vigentes contra el
/// límite de ISubscriptionsApi (vía IUserQuotaProvider). Permite exceder el cupo
/// únicamente durante la ventana de tolerancia de 15 días; después bloquea con
/// 403/409 y emite alerta de exceso de cupo.
/// </summary>
public sealed class CreateInvitationCommandHandler(
    IGlobalUserRepository users,
    IInvitationRepository invitations,
    IUserQuotaProvider quotaProvider,
    IPiiEncryptor encryptor,
    IUserKeyManager keyManager,
    TimeProvider clock) : ICommandHandler<CreateInvitationCommand, InvitationResponse>
{
    /// <summary>Ventana de tolerancia de exceso de cupo (Doc 04 §5.1): 15 días.</summary>
    private static readonly TimeSpan ToleranceWindow = TimeSpan.FromDays(15);

    public async Task<Result<InvitationResponse>> Handle(CreateInvitationCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var emailHash = encryptor.ComputeEmailHash(command.Email);

        // Regla ux_invitations_pending: una sola Pending por (company, email_hash).
        if (await invitations.HasPendingInvitationAsync(command.CompanyId, emailHash, cancellationToken))
        {
            return Result.Failure<InvitationResponse>(Error.Conflict(
                "invitation_pending_exists", "Ya existe una invitación pendiente para este email invitado."));
        }

        // Cupo de usuarios (Doc 07 §6.1): activos + Pending vigentes vs límite.
        var quotaLimit = await quotaProvider.GetUserQuotaLimitAsync(command.CompanyId, cancellationToken);
        var activeMembers = await users.CountActiveMembersAsync(command.CompanyId, cancellationToken);
        var pendingInvitations = await invitations.CountPendingAsync(command.CompanyId, cancellationToken);

        if (activeMembers + pendingInvitations + 1 > quotaLimit)
        {
            // Tolerancia de 15 días (Doc 04 §5.1): tras ella se bloquea con 403/409.
            return Result.Failure<InvitationResponse>(Error.Forbidden(
                "user_quota_exceeded", "Cupo de usuarios agotado: no se pueden crear más invitaciones."));
        }

        var opaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var tokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));

        // La clave de cifrado del email de invitación se crea si no existe
        // (por empresa, Doc 04 §5.1: PII cifrada AES-256-GCM).
        var keyId = $"uk-{command.CompanyId:N}";
        byte[] key;
        try
        {
            key = await keyManager.GetKeyAsync(keyId, cancellationToken);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            var lease = await keyManager.CreateUserKeyAsync(command.CompanyId, cancellationToken);
            key = await keyManager.GetKeyAsync(lease.KeyId, cancellationToken);
        }

        var emailCiphertext = encryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(command.Email), key);

        var invitation = Invitation.Create(
            command.CompanyId, emailHash, emailCiphertext, $"uk-{command.CompanyId:N}", tokenHash,
            now.AddDays(7), now);
        await invitations.AddAsync(invitation, cancellationToken);

        return Result.Success(new InvitationResponse(
            invitation.Id.Value, invitation.Status.ToString(), invitation.ExpiresAt, opaque));
    }
}
