using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core de Refresh Tokens de un solo uso (Doc 04 §3.3). Tabla
/// global sin RLS: los tokens pertenecen a la sesión base global del usuario.
/// </summary>
public sealed class RefreshTokenRepository(IdentityDbContext dbContext) : IRefreshTokenRepository
{
    public Task<RefreshToken?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
        => dbContext.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

    public async Task AddAsync(RefreshToken token, CancellationToken ct = default)
        => await dbContext.RefreshTokens.AddAsync(token, ct);

    public Task UpdateAsync(RefreshToken token, CancellationToken ct = default)
        => Task.FromResult(dbContext.RefreshTokens.Update(token));

    public async Task RevokeAllBySessionAsync(SessionId sessionId, DateTimeOffset occurredAtUtc, CancellationToken ct = default)
    {
        var tokens = await dbContext.RefreshTokens
            .Where(t => t.SessionId == sessionId && t.RevokedAt == null)
            .ToListAsync(ct);

        foreach (var token in tokens)
        {
            token.Revoke(occurredAtUtc);
        }
    }
}
