using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core de sesiones base globales (Doc 04 §4.3). Tabla global
/// sin RLS: la sesión pertenece al Principal Global, no a una empresa.
/// </summary>
public sealed class UserSessionRepository(IdentityDbContext dbContext) : IUserSessionRepository
{
    public Task<UserSession?> GetByIdAsync(SessionId id, CancellationToken ct = default)
        => dbContext.UserSessions.FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<UserSession>> GetActiveByUserAsync(UserId userId, CancellationToken ct = default)
    {
        var sessions = await dbContext.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .ToListAsync(ct);
        return sessions.AsReadOnly();
    }

    public async Task AddAsync(UserSession session, CancellationToken ct = default)
        => await dbContext.UserSessions.AddAsync(session, ct);

    public Task UpdateAsync(UserSession session, CancellationToken ct = default)
        => Task.FromResult(dbContext.UserSessions.Update(session));
}
