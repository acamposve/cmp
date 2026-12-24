using System.Security.Cryptography;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Domain;

namespace Cmp.Modules.Identity.Application.Handlers;

/// <summary>
/// Rotación de refresh token (Doc 04 §3.3): un solo uso; si se presenta un token
/// ya rotado (detección de robo), revoca inmediatamente TODA la UserSession y
/// emite SessionRevoked con prioridad HighPriorityRevocation vía IOutboxWriter.
/// </summary>
public sealed class RefreshTokenCommandHandler(
    IGlobalUserRepository users,
    IUserSessionRepository sessions,
    IRefreshTokenRepository refreshTokens,
    IJwtTokenService tokenService,
    IOutboxWriter outbox,
    Cmp.BuildingBlocks.Application.IUnitOfWork unitOfWork,
    TimeProvider clock,
    IContextRoleResolver roleResolver) : ICommandHandler<RefreshTokenCommand, RefreshResponse>
{
    public async Task<Result<RefreshResponse>> Handle(RefreshTokenCommand command, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var tokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command.RefreshToken));
        var stored = await refreshTokens.GetByTokenHashAsync(tokenHash, cancellationToken);

        // Token desconocido: rechazo neutro (Doc 04 §3.3).
        if (stored is null)
        {
            return Result.Failure<RefreshResponse>(Error.Unauthorized("refresh_invalid", "Refresh token inválido."));
        }

        // Detección de robo: un token ya rotado presentado de nuevo revoca TODA
        // la sesión y emite SessionRevoked (HighPriorityRevocation, Doc 04 §3.3).
        // La revocación se persiste explícitamente: el UnitOfWorkBehavior no
        // persiste resultados fallidos (Doc 04 §3.3, fail-closed).
        if (stored.RotatedAt is not null)
        {
            var theftUser = await users.GetByIdAsync(stored.UserId, cancellationToken);
            theftUser?.RevokeAllSessions("TokenTheftDetected", now);
            await refreshTokens.RevokeAllBySessionAsync(stored.SessionId, now, cancellationToken);

            await outbox.EnqueueAsync(new IntegrationEventEnvelope(
                EventId: Guid.CreateVersion7(),
                EventType: "SessionRevoked",
                OccurredAtUtc: now,
                CompanyId: null,
                ProductId: null,
                SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
                CorrelationId: Guid.CreateVersion7(),
                Priority: EventPriority.HighPriorityRevocation,
                Payload: JsonSerializer.SerializeToDocument(new
                {
                    userId = stored.UserId.Value,
                    sessionId = stored.SessionId.Value,
                    revokedAt = now,
                    reason = "TokenTheftDetected"
                })), cancellationToken);

            await unitOfWork.SaveChangesAsync(cancellationToken);

            return Result.Failure<RefreshResponse>(Error.Unauthorized("refresh_reuse_detected", "Refresh token reutilizado: sesión revocada."));
        }

        if (!stored.IsUsable(now))
        {
            return Result.Failure<RefreshResponse>(Error.Unauthorized("refresh_invalid", "Refresh token inválido o expirado."));
        }

        var session = await sessions.GetByIdAsync(stored.SessionId, cancellationToken);
        if (session is null || !session.IsActive)
        {
            return Result.Failure<RefreshResponse>(Error.Unauthorized("session_invalid", "La sesión no es válida."));
        }

        // Rotación de un solo uso (Doc 04 §3.3): marca el actual y emite uno nuevo.
        stored.MarkRotated(now);
        await refreshTokens.UpdateAsync(stored, cancellationToken);

        var newOpaque = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var newHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(newOpaque));
        await refreshTokens.AddAsync(new RefreshToken(SessionId.New(), stored.SessionId, stored.UserId, newHash, now.AddDays(14)), cancellationToken);

        var accessToken = tokenService.IssueContextualToken(new ContextualTokenRequest(
            stored.UserId.Value, null, null,
            // W4-T7b: rol canónico del contexto global (Doc 05 §3); antes
            // "PlatformUser", un valor que la SPA no reconoce como portal.
            await GlobalContextRoleAsync(stored.UserId, cancellationToken),
            ["pwd"], stored.SessionId.Value, now, 10));

        return Result.Success(new RefreshResponse(accessToken.Token, newOpaque, accessToken.ExpiresAtUtc));
    }

    /// <summary>
    /// W4-T7b: rol del contexto global (Doc 05 §3): el del directorio de
    /// administradores de plataforma o el neutro de mínimo privilegio.
    /// </summary>
    private async Task<string> GlobalContextRoleAsync(UserId userId, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken);
        return user is null ? ContextRoles.LeastPrivilege : ContextRoles.Global(roleResolver, user);
    }
}
