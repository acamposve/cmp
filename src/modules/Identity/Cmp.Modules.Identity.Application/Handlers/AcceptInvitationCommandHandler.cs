using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Aceptación de invitación (Doc 04 §5.1): si existe un GlobalUser con el mismo
/// email_hash solo se crea la CompanyMembership; si no existe, se crea el
/// GlobalUser + la membresía. La invitación pasa a Accepted (un solo uso).
/// </summary>
public sealed class AcceptInvitationCommandHandler(
    IGlobalUserRepository users,
    IInvitationRepository invitations,
    IPasswordHasher hasher,
    IPiiEncryptor encryptor,
    IUserKeyManager keyManager,
    TimeProvider clock) : ICommandHandler<AcceptInvitationCommand, AcceptInvitationResponse>
{
    public async Task<Result<AcceptInvitationResponse>> Handle(AcceptInvitationCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var tokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command.Token));
        var invitation = await invitations.GetByTokenHashAsync(tokenHash, cancellationToken);
        if (invitation is null)
        {
            return Result.Failure<AcceptInvitationResponse>(Error.NotFound("invitation_not_found", "La invitación no existe o ya fue utilizada."));
        }

        // El email del invitado viene cifrado en la invitación (Doc 13 §4): se usa
        // su email_hash almacenado para localizar/crear el GlobalUser.
        var emailHash = invitation.EmailHash;
        var existing = await users.GetByEmailHashAsync(emailHash, cancellationToken);

        GlobalUser user;
        if (existing is not null)
        {
            // Usuario existente: solo se crea la CompanyMembership (Doc 04 §5.1).
            user = existing;
        }
        else
        {
            // Usuario nuevo: crear GlobalUser + membresía (Doc 04 §5.1).
            var passwordHash = PasswordHash.Create(hasher.Hash(command.Password))
                ?? throw new InvalidOperationException("El hash de contraseña generado no es válido.");
            var key = await keyManager.CreateUserKeyAsync(UserId.New().Value, cancellationToken);
            var emailCiphertext = encryptor.Encrypt(
                System.Text.Encoding.UTF8.GetBytes(command.DisplayName), await keyManager.GetKeyAsync(key.KeyId, cancellationToken));
            user = GlobalUser.Register(
                UserId.New(), emailHash, emailCiphertext, key.KeyId,
                null, key.KeyId, passwordHash, now);
        }

        var membership = user.AddMembership(invitation.CompanyId, now);
        invitation.Accept(user.Id.Value, now);

        return Result.Success(new AcceptInvitationResponse(
            user.Id.Value, invitation.CompanyId, membership.Id.Value, null, null));
    }
}

/// <summary>Cancelación de invitación Pending (Doc 04 §5.1): DELETE /api/v1/invitations/{id}.</summary>
public sealed class CancelInvitationCommandHandler(
    IInvitationRepository invitations,
    TimeProvider clock) : ICommandHandler<CancelInvitationCommand>
{
    public async Task<Result> Handle(CancelInvitationCommand command, CancellationToken cancellationToken)
    {
        var invitation = await invitations.GetByIdAsync(new InvitationId(command.InvitationId), cancellationToken);
        if (invitation is null)
        {
            return Result.Failure(Error.NotFound("invitation_not_found", "La invitación no existe."));
        }

        invitation.Cancel(clock.GetUtcNow().UtcDateTime);
        return Result.Success();
    }
}
