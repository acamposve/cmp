using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Identity.Application;

/// <summary>Creación de invitación con control de cupo (Doc 04 §5.1, Doc 07 §6.1).</summary>
public sealed record CreateInvitationCommand(Guid CompanyId, string Email, string Role) : ICommand<InvitationResponse>;

/// <summary>Respuesta de creación de invitación (Doc 04 §5.1). Sin PII en eventos.
/// El token opaco se devuelve SOLO en la respuesta HTTP (en producción se entrega
/// por email; nunca se persiste en claro ni se emite en eventos).</summary>
public sealed record InvitationResponse(Guid InvitationId, string Status, DateTimeOffset ExpiresAtUtc, string? InvitationToken = null);

/// <summary>Aceptación de invitación (Doc 04 §5.1): crea usuario o solo membresía.</summary>
public sealed record AcceptInvitationCommand(string Token, string Password, string DisplayName) : ICommand<AcceptInvitationResponse>;

/// <summary>Respuesta de aceptación (Doc 04 §5.1).</summary>
public sealed record AcceptInvitationResponse(Guid UserId, Guid CompanyId, Guid MembershipId, string? AccessToken, string? RefreshToken);

/// <summary>Cancelación de invitación Pending (Doc 04 §5.1).</summary>
public sealed record CancelInvitationCommand(Guid InvitationId) : ICommand;

/// <summary>Consulta de sesiones activas del usuario (Doc 04 §4.3).</summary>
public sealed record ListSessionsQuery(Guid UserId) : IQuery<IReadOnlyList<SessionInfo>>;

/// <summary>Sesión activa del usuario (Doc 04 §4.3). Sin PII.</summary>
public sealed record SessionInfo(Guid SessionId, DateTimeOffset StartedAtUtc, bool IsActive);

/// <summary>Revocación de una sesión (Doc 04 §4.3).</summary>
public sealed record RevokeSessionCommand(Guid UserId, Guid SessionId) : ICommand;
