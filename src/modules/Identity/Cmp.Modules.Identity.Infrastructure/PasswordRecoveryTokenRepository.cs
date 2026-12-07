using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Repositorio EF Core de tokens de recuperación de contraseña (Doc 04 §5.2).
/// Tabla global sin RLS; en BD solo el hash SHA-256 del token opaco.
/// </summary>
public sealed class PasswordRecoveryTokenRepository(IdentityDbContext dbContext) : IPasswordRecoveryTokenRepository
{
    public Task<PasswordRecoveryToken?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
        => dbContext.Set<PasswordRecoveryToken>().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

    public async Task AddAsync(PasswordRecoveryToken token, CancellationToken ct = default)
        => await dbContext.AddAsync(token, ct);

    public Task UpdateAsync(PasswordRecoveryToken token, CancellationToken ct = default)
        => Task.FromResult(dbContext.Update(token));
}
