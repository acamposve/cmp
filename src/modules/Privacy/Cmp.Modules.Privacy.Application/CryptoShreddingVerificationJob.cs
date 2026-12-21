using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Privacy.Application;

/// <summary>
/// CryptoShreddingVerificationJob (Doc 13 §4.3 regla 4): re-verifica periódicamente
/// que los titulares con shredding ejecutado siguen irrecuperables — las claves
/// individuales siguen inexistentes en el Secret Manager (Doc 04 §2.2). Ante
/// deriva (claves reaparecidas tras una restauración indebida), registra el
/// hallazgo como fallo crítico: la PII nunca debe "revivir" (constitution §16.2).
/// </summary>
public sealed partial class CryptoShreddingVerificationJob(
    IShreddingExecutionRepository executions,
    ICryptoShreddingOrchestrator shredding,
    ILogger<CryptoShreddingVerificationJob> logger)
{
    /// <summary>
    /// Re-verifica las ejecuciones recientes (Doc 13 §4.3): cada titular con
    /// shredding ejecutado debe seguir reportando claves inexistentes en Identity.
    /// Devuelve el número de ejecuciones verificadas.
    /// </summary>
    public async Task<int> VerifyRecentExecutionsAsync(int limit = 100, CancellationToken ct = default)
    {
        var executionsToVerify = await executions.ListRecentAsync(limit, ct);
        var verified = 0;

        foreach (var execution in executionsToVerify)
        {
            ct.ThrowIfCancellationRequested();

            var stillShredded = await shredding.IsShreddedAsync(execution.UserId, ct);
            if (!stillShredded)
            {
                // Fail-closed: una ejecución previa que ya no se verifica es una
                // anomalía crítica (posible "resurrección" de PII tras restauración).
                LogVerificationDrift(execution.UserId, execution.Id.Value);
                continue;
            }

            verified++;
        }

        if (executionsToVerify.Count > 0)
        {
            LogCycleCompleted(verified, executionsToVerify.Count);
        }

        return verified;
    }

    [LoggerMessage(Level = LogLevel.Critical,
        Message = "Crypto-shredding verification drift: user {UserId} (execution {ExecutionId}) is no longer reported as shredded; PII may have been restored. Immediate action required.")]
    private partial void LogVerificationDrift(Guid userId, Guid executionId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Crypto-shredding re-verification completed: {VerifiedCount}/{TotalCount} executions still irrecuperable.")]
    private partial void LogCycleCompleted(int verifiedCount, int totalCount);
}
