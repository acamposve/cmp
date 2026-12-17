using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Job CredentialRotationSweeper (Doc 09 §3.3 regla 2, constitution §11.5): purga
/// el secreto anterior al vencer la ventana de coexistencia y marca Expired las
/// credenciales con expires_at vencido. Idempotente: re-ejecuciones sin efecto.
/// </summary>
public sealed partial class CredentialRotationSweeper(
    IM2mCredentialRepository credentials,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<CredentialRotationSweeper> logger)
{
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Credential rotation sweep: {Purged} grace windows closed, {Expired} credentials expired.")]
    private partial void LogSweepCompleted(int purged, int expired);

    /// <summary>Purga secretos anteriores vencidos y expira credenciales vencidas.</summary>
    public async Task<CredentialSweepSummary> RunAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var purged = 0;
        var expired = 0;

        foreach (var credential in await credentials.ListWithExpiredGraceAsync(now, ct))
        {
            if (credential.CompleteRotation(now))
            {
                purged++;
            }
        }

        foreach (var credential in await credentials.ListExpiredAsync(now, ct))
        {
            if (credential.Expire(now))
            {
                expired++;
            }
        }

        if (purged > 0 || expired > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        var summary = new CredentialSweepSummary(purged, expired);
        if (summary.Total > 0)
        {
            LogSweepCompleted(summary.GraceWindowsClosed, summary.CredentialsExpired);
        }

        return summary;
    }
}

/// <summary>Resumen de una pasada del sweeper (Doc 09 §3.3).</summary>
public sealed record CredentialSweepSummary(int GraceWindowsClosed, int CredentialsExpired)
{
    public int Total => GraceWindowsClosed + CredentialsExpired;
}
