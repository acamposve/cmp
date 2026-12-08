using System.Security.Cryptography;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Recuperación de contraseña (Doc 04 §5.2): respuesta neutra 202 (también para
/// cuentas Deactivated), token opaco SHA-256 de corta duración (15 min).
/// </summary>
public sealed class PasswordRecoveryCommandHandler(
    IGlobalUserRepository users,
    IPasswordRecoveryTokenRepository recoveryTokens,
    IPiiEncryptor encryptor,
    TimeProvider clock) : ICommandHandler<PasswordRecoveryCommand>
{
    public async Task<Result> Handle(PasswordRecoveryCommand command, CancellationToken cancellationToken)
    {
        var emailHash = encryptor.ComputeEmailHash(command.Email);
        var user = await users.GetByEmailHashAsync(emailHash, cancellationToken);

        // Respuesta neutra: no se revela si el email existe o está Deactivated
        // (anti-enumeración, Doc 04 §5.2). El token solo se genera para Active.
        if (user is not null && user.Status == UserStatus.Active)
        {
            var opaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(opaque));
            await recoveryTokens.AddAsync(
                PasswordRecoveryToken.Create(user.Id, hash, clock.GetUtcNow().UtcDateTime), cancellationToken);
        }

        return Result.Success();
    }
}

/// <summary>
/// Restablecimiento de contraseña (Doc 04 §5.2): consume el token opaco (un solo
/// uso), reemplaza el hash Argon2id y revoca TODAS las sesiones activas.
/// </summary>
public sealed class ResetPasswordCommandHandler(
    IGlobalUserRepository users,
    IPasswordRecoveryTokenRepository recoveryTokens,
    IPasswordHasher hasher,
    TimeProvider clock) : ICommandHandler<ResetPasswordCommand>
{
    public async Task<Result> Handle(ResetPasswordCommand command, CancellationToken cancellationToken)
    {
        var tokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command.Token));
        var token = await recoveryTokens.GetByTokenHashAsync(tokenHash, cancellationToken);
        if (token is null || !token.IsUsable(clock.GetUtcNow().UtcDateTime))
        {
            return Result.Failure(Error.Validation("recovery_token_invalid", "Token de recuperación inválido o expirado."));
        }

        var user = await users.GetByIdAsync(token.UserId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
        {
            return Result.Failure(Error.Validation("recovery_invalid", "Token de recuperación inválido o expirado."));
        }

        var newHash = hasher.Hash(command.NewPassword);
        var passwordHash = PasswordHash.Create(newHash);
        if (passwordHash is null)
        {
            return Result.Failure(Error.Validation("password_invalid", "La contraseña no cumple la política."));
        }

        // Revoca TODAS las sesiones activas (Doc 04 §5.2) + PasswordChanged event.
        user.ChangePassword(passwordHash, clock.GetUtcNow().UtcDateTime);
        token.MarkUsed(clock.GetUtcNow().UtcDateTime);

        await users.UpdateAsync(user, cancellationToken);
        await recoveryTokens.UpdateAsync(token, cancellationToken);

        return Result.Success();
    }
}
