using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;
using MediatR;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Ejecuta el Crypto-Shredding (Doc 04 §2.2, pruebas U12/I13): destruye
/// IRREVERSIBLEMENTE la clave individual del usuario en el Secret Manager y purga
/// las columnas cifradas del agregado. Jamás toca cmp_audit (solo contiene
/// actor_id UUID, sin PII). Exige cuenta Deactivated; idempotente.
/// </summary>
public sealed class ExecuteCryptoShreddingCommandHandler(
    IGlobalUserRepository users,
    IUserKeyManager userKeyManager)
    : ICommandHandler<ExecuteCryptoShreddingCommand>
{
    public async Task<Result> Handle(ExecuteCryptoShreddingCommand command, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(command.UserId), cancellationToken);
        if (user is null)
        {
            return Result.Failure(Error.NotFound(
                "Identity.User.NotFound", "No existe un usuario con ese identificador."));
        }

        if (user.Status != UserStatus.Deactivated)
        {
            return Result.Failure(Error.Conflict(
                "Identity.CryptoShredding.UserNotDeactivated",
                "El Crypto-Shredding exige que la cuenta esté desactivada (Doc 04 §2.2)."));
        }

        // 1. Destrucción irreversible de la clave individual en el Secret Manager.
        // Idempotente: si los key_id ya son NULL (shredding previo), no hay nada que destruir.
        if (user.EmailKeyId is not null || user.DisplayNameKeyId is not null)
        {
            await userKeyManager.DestroyUserKeysAsync(
                user.Id.Value, user.EmailKeyId ?? string.Empty, user.DisplayNameKeyId ?? string.Empty, cancellationToken);
        }

        // 2. Purga de columnas cifradas y factores MFA en el agregado (tumba con email_hash).
        user.ExecuteCryptoShredding(DateTimeOffset.UtcNow);

        await users.UpdateAsync(user, cancellationToken);

        return Result.Success();
    }
}
