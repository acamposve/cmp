using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;
using MediatR;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Registra un Principal Global (Doc 04 §2.1, prueba U1/U2). Valida unicidad
/// global por email_hash (consulta previa; ux_users_email_hash es la última línea
/// de defensa ante carreras), cifra la PII con clave individual AES-256-GCM y
/// hashea la contraseña con Argon2id (Doc 04 §2.3).
/// </summary>
public sealed class RegisterGlobalUserCommandHandler(
    IGlobalUserRepository users,
    IPasswordHasher passwordHasher,
    IUserKeyManager userKeyManager,
    IPiiEncryptor piiEncryptor)
    : ICommandHandler<RegisterGlobalUserCommand, Guid>
{
    public async Task<Result<Guid>> Handle(RegisterGlobalUserCommand command, CancellationToken cancellationToken)
    {
        var email = EmailAddress.Create(command.Email);
        if (email is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Identity.Email.Invalid", "El email no cumple el formato requerido."));
        }

        var passwordHash = PasswordHash.Create(passwordHasher.Hash(command.Password));
        if (passwordHash is null)
        {
            return Result.Failure<Guid>(Error.Validation(
                "Identity.Password.Invalid", "La contraseña no cumple la política mínima."));
        }

        // Unicidad global por email_hash (Doc 04 §2.2, prueba U2).
        var emailHash = piiEncryptor.ComputeEmailHash(email.Value);
        if (await users.ExistsByEmailHashAsync(emailHash, cancellationToken))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Identity.Email.Duplicate", "Ya existe una cuenta con ese correo electrónico."));
        }

        // Clave individual de 256 bits custodiada en Secret Manager (Doc 04 §2.2).
        var userId = UserId.New();
        var keyLease = await userKeyManager.CreateUserKeyAsync(userId.Value, cancellationToken);
        var key = await userKeyManager.GetKeyAsync(keyLease.KeyId, cancellationToken);

        var emailCiphertext = piiEncryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(email.Value), key);
        var displayNameCiphertext = string.IsNullOrWhiteSpace(command.DisplayName)
            ? null
            : piiEncryptor.Encrypt(System.Text.Encoding.UTF8.GetBytes(command.DisplayName.Trim()), key);

        var user = GlobalUser.Register(
            userId,
            emailHash,
            emailCiphertext,
            keyLease.KeyId,
            displayNameCiphertext,
            keyLease.KeyId,
            passwordHash,
            DateTimeOffset.UtcNow);

        await users.AddAsync(user, cancellationToken);

        return Result.Success(user.Id.Value);
    }
}
