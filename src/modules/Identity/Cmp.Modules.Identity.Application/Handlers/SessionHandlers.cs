using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>Cierre de sesión (Doc 04 §4.3): revoca la sesión y emite SessionRevoked.</summary>
public sealed class LogoutCommandHandler(
    IGlobalUserRepository users,
    IUserSessionRepository sessions,
    TimeProvider clock) : ICommandHandler<LogoutCommand>
{
    public async Task<Result> Handle(LogoutCommand command, CancellationToken cancellationToken)
    {
        var session = await sessions.GetByIdAsync(new SessionId(command.SessionId), cancellationToken);

        // W4-T7b: una sesión ajena responde igual que una inexistente (404).
        if (session is null || (command.CallerUserId is { } caller && session.UserId.Value != caller))
        {
            return Result.Failure(Error.NotFound("session_not_found", "La sesión no existe."));
        }

        var user = await users.GetByIdAsync(session.UserId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(Error.NotFound("session_not_found", "La sesión no existe."));
        }

        user.RevokeSession(session.Id, "Logout", clock.GetUtcNow().UtcDateTime);
        return Result.Success();
    }
}

/// <summary>Consulta de sesiones activas del usuario (Doc 04 §4.3). Sin PII.</summary>
public sealed class ListSessionsQueryHandler(IUserSessionRepository sessionRepository)
    : IQueryHandler<ListSessionsQuery, IReadOnlyList<SessionInfo>>
{
    public async Task<Result<IReadOnlyList<SessionInfo>>> Handle(ListSessionsQuery query, CancellationToken cancellationToken)
    {
        var sessions = await sessionRepository.GetActiveByUserAsync(new UserId(query.UserId), cancellationToken);
        return Result.Success<IReadOnlyList<SessionInfo>>([.. sessions
            .Select(s => new SessionInfo(s.Id.Value, s.OpenedAt, s.IsActive))]);
    }
}

/// <summary>Revocación de una sesión propia (Doc 04 §4.3).</summary>
public sealed class RevokeSessionCommandHandler(
    IGlobalUserRepository users,
    TimeProvider clock) : ICommandHandler<RevokeSessionCommand>
{
    public async Task<Result> Handle(RevokeSessionCommand command, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(command.UserId), cancellationToken);
        if (user is null)
        {
            return Result.Failure(Error.NotFound("user_not_found", "El usuario no existe."));
        }

        user.RevokeSession(new SessionId(command.SessionId), "AdministrativeRevocation", clock.GetUtcNow().UtcDateTime);
        return Result.Success();
    }
}
