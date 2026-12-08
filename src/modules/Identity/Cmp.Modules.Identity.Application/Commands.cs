using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Identity.Application;

/// <summary>Registra un nuevo Principal Global (Doc 04 §2.1). La PII se cifra en el handler.</summary>
public sealed record RegisterGlobalUserCommand(
    string Email,
    string DisplayName,
    string Password) : ICommand<Guid>;

/// <summary>Desactiva la cuenta (baja lógica): revoca sesiones y membresías (Doc 04 §2.1, §6.6).</summary>
public sealed record DeactivateUserCommand(Guid UserId, string Reason) : ICommand;

/// <summary>
/// Ejecuta el Crypto-Shredding (Doc 04 §2.2): destruye la clave individual del
/// usuario y purga las columnas cifradas. Exige cuenta Deactivated previa.
/// </summary>
public sealed record ExecuteCryptoShreddingCommand(Guid UserId) : ICommand;

/// <summary>Suspende una membresía Active (dispara MembershipSuspended en el Outbox, Doc 04 §5.4).</summary>
public sealed record SuspendMembershipCommand(Guid UserId, Guid MembershipId, string Reason) : ICommand;

/// <summary>
/// Perfil del usuario: el descifrado de PII ocurre EXCLUSIVAMENTE en memoria en
/// este handler autorizado; jamás en logs, eventos ni tokens (Doc 04 §6.2).
/// </summary>
public sealed record GetUserProfileQuery(Guid UserId) : IQuery<UserProfileResponse>;

/// <summary>Respuesta del perfil. Los valores en claro solo existen en memoria del handler.</summary>
public sealed record UserProfileResponse(
    Guid UserId,
    string Email,
    string? DisplayName,
    string Status,
    string MfaEnrollmentState);
