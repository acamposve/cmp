using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Inscripción de factor MFA (Doc 04 §3.1, §6.4): TOTP (genera semilla Base32 y
/// exige verificar un código), WebAuthn (attestation) o EmailCode (CSPRNG 6
/// dígitos). El secreto se cifra con la clave individual del usuario (AES-256-GCM).
/// </summary>
public sealed class EnrollMfaCommandHandler(
    IGlobalUserRepository users,
    ITotpService totp,
    IPiiEncryptor encryptor,
    IUserKeyManager keyManager,
    IPendingMfaEnrollmentStore pendingEnrollments,
    TimeProvider clock) : ICommandHandler<EnrollMfaCommand, EnrollMfaResponse>
{
    public async Task<Result<EnrollMfaResponse>> Handle(EnrollMfaCommand command, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(command.UserId), cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
        {
            return Result.Failure<EnrollMfaResponse>(Error.NotFound("user_not_found", "El usuario no existe."));
        }

        if (!Enum.TryParse<MfaFactorType>(command.FactorType, out var factorType))
        {
            return Result.Failure<EnrollMfaResponse>(Error.Validation("mfa_factor_invalid", "Tipo de factor no soportado."));
        }

        var now = clock.GetUtcNow().UtcDateTime;

        switch (factorType)
        {
            case MfaFactorType.Totp:
                return await EnrollTotpAsync(user, command, cancellationToken);

            case MfaFactorType.EmailCode:
                // EmailCode no requiere verificación en la inscripción: el código
                // se genera en cada login (Doc 04 §6.4).
                user.EnrollMfaFactor(MfaFactorType.EmailCode, [], now);
                return Result.Success(new EnrollMfaResponse(null, true));

            case MfaFactorType.WebAuthn:
                if (string.IsNullOrWhiteSpace(command.WebAuthnAttestation))
                {
                    return Result.Failure<EnrollMfaResponse>(Error.Validation("webauthn_attestation_required", "El attestation WebAuthn es obligatorio."));
                }

                user.EnrollMfaFactor(MfaFactorType.WebAuthn, System.Text.Encoding.UTF8.GetBytes(command.WebAuthnAttestation), now);
                return Result.Success(new EnrollMfaResponse(null, true));

            default:
                return Result.Failure<EnrollMfaResponse>(Error.Validation("mfa_factor_invalid", "El factor no está soportado."));
        }
    }

    /// <summary>
    /// Inscripción TOTP (Doc 04 §6.4): genera la semilla UNA vez, la devuelve en
    /// Base32 para el QR y exige verificar un código válido contra ESA semilla
    /// antes de confirmar. W4-T7b: la semilla pendiente se conserva en
    /// IPendingMfaEnrollmentStore; antes se regeneraba en cada llamada y el código
    /// del usuario nunca verificaba contra la semilla mostrada en el QR.
    /// </summary>
    private async Task<Result<EnrollMfaResponse>> EnrollTotpAsync(GlobalUser user, EnrollMfaCommand command, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        if (string.IsNullOrWhiteSpace(command.TotpCode))
        {
            // Primera fase: generar la semilla UNA vez, conservarla pendiente y
            // devolverla en Base32 para el QR; aún no confirma.
            var newSecret = totp.GenerateSecret();
            await pendingEnrollments.SaveAsync(user.Id.Value, newSecret, now.AddMinutes(10), ct);
            return Result.Success(new EnrollMfaResponse(newSecret, false));
        }

        // Segunda fase: verificar contra la semilla pendiente (la del QR).
        var pendingSecret = await pendingEnrollments.GetAsync(user.Id.Value, now, ct);
        if (pendingSecret is null)
        {
            return Result.Failure<EnrollMfaResponse>(Error.Validation(
                "totp_enrollment_expired", "No hay una inscripción TOTP pendiente; solicite una nueva semilla."));
        }

        if (!totp.Verify(pendingSecret, command.TotpCode!, clock.GetUtcNow().UtcDateTime))
        {
            return Result.Failure<EnrollMfaResponse>(Error.Validation("totp_code_invalid", "El código TOTP no es válido."));
        }

        var key = await keyManager.GetKeyAsync($"uk-{user.Id.Value:N}", ct);
        var secretCiphertext = encryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(pendingSecret), key);
        user.EnrollMfaFactor(MfaFactorType.Totp, secretCiphertext, clock.GetUtcNow().UtcDateTime);
        await pendingEnrollments.RemoveAsync(user.Id.Value, ct);
        return Result.Success(new EnrollMfaResponse(null, true));
    }
}
