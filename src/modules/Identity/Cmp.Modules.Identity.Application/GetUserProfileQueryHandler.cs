using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;
using MediatR;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Consulta el perfil del usuario (Doc 04 §6.2): el descifrado de PII ocurre
/// EXCLUSIVAMENTE en memoria dentro de este handler autorizado. El resultado
/// jamás se persiste en logs, eventos de integración, tokens ni auditoría.
/// </summary>
public sealed class GetUserProfileQueryHandler(
    IGlobalUserRepository users,
    IUserKeyManager userKeyManager,
    IPiiEncryptor piiEncryptor)
    : IQueryHandler<GetUserProfileQuery, UserProfileResponse>
{
    public async Task<Result<UserProfileResponse>> Handle(GetUserProfileQuery query, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(query.UserId), cancellationToken);
        if (user is null)
        {
            return Result.Failure<UserProfileResponse>(Error.NotFound(
                "Identity.User.NotFound", "No existe un usuario con ese identificador."));
        }

        if (user.EmailCiphertext is null)
        {
            // Tumba tras Crypto-Shredding: la PII es irrecuperable por diseño.
            return Result.Failure<UserProfileResponse>(Error.NotFound(
                "Identity.Profile.PiiShredded", "La PII del usuario fue eliminada criptográficamente."));
        }

        // Descifrado en memoria con la clave individual resuelta del Secret Manager.
        var key = await userKeyManager.GetKeyAsync(user.EmailKeyId!, cancellationToken);
        var email = System.Text.Encoding.UTF8.GetString(piiEncryptor.Decrypt(user.EmailCiphertext, key));

        string? displayName = null;
        if (user.DisplayNameCiphertext is not null)
        {
            displayName = System.Text.Encoding.UTF8.GetString(
                piiEncryptor.Decrypt(user.DisplayNameCiphertext, key));
        }

        return Result.Success(new UserProfileResponse(
            user.Id.Value,
            email,
            displayName,
            user.Status.ToString(),
            user.MfaEnrollmentState.ToString()));
    }
}
