using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Audit.PublicApi;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Audit.Application;

/// <summary>
/// Job de verificación periódica de la cadena (Doc 11 §4.3), invocado por
/// Cmp.Worker: verificación incremental cada 6 h y completa semanal. Ante hash
/// roto o salto de secuencia, registra el incidente y detiene la verificación
/// en el punto exacto del primer bloque inválido.
/// </summary>
public sealed partial class AuditChainVerificationJob(
    IAuditApi auditApi,
    ILogger<AuditChainVerificationJob> logger)
{
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Audit chain verification OK: {Entries} entries in window {From}..{To}.")]
    private partial void LogVerificationOk(long entries, DateOnly from, DateOnly to);

    [LoggerMessage(Level = LogLevel.Critical,
        Message = "AUDIT CHAIN BROKEN at entry {AuditId}: {Reason}. Security incident raised; retention purge is blocked until resolution.")]
    private partial void LogChainBroken(Guid? auditId, string? reason);

    /// <summary>Verifica la ventana indicada y devuelve el resultado (Doc 11 §4.3).</summary>
    public async Task<ChainVerificationResult> VerifyAsync(
        DateOnly fromMonth, DateOnly toMonth, CancellationToken ct = default)
    {
        var result = await auditApi.VerifyChainAsync(fromMonth, toMonth, ct);

        if (result.IsValid)
        {
            LogVerificationOk(result.EntriesVerified, fromMonth, toMonth);
        }
        else
        {
            // Incidente crítico (Doc 11 §4.3 regla 2): notificación inmediata a
            // CMP Admin; la purga por retención queda bloqueada hasta resolución.
            LogChainBroken(result.BrokenAtAuditId, result.FailureReason);
        }

        return result;
    }
}

/// <summary>
/// Adaptador del puerto transversal IAuditRecorder (Doc 01 §4.4) al contrato del
/// módulo Audit: los demás módulos auditan sin acoplarse a Audit.Infrastructure.
/// </summary>
public sealed class BuildingBlocksAuditRecorder(Cmp.Modules.Audit.PublicApi.IAuditApi auditApi)
    : Cmp.BuildingBlocks.Application.IAuditRecorder
{
    public Task RecordAsync(Cmp.BuildingBlocks.Application.AuditEntryDraft draft, CancellationToken ct = default)
        => auditApi.RecordAsync(new PublicApi.AuditEntryDraft(
            Map(draft.Category),
            Map(draft.ActorType),
            draft.ActorId,
            draft.CompanyId,
            draft.Operation,
            draft.Entity,
            draft.EntityId,
            draft.BeforeState,
            draft.AfterState,
            new PublicApi.AuditOriginDto(draft.Origin.IpAddress, draft.Origin.UserAgent, draft.Origin.Host),
            draft.CorrelationId), ct);

    private static PublicApi.AuditCategoryDto Map(AuditEventCategory category) => category switch
    {
        AuditEventCategory.Identity => PublicApi.AuditCategoryDto.Identity,
        AuditEventCategory.Users => PublicApi.AuditCategoryDto.Users,
        AuditEventCategory.Authorization => PublicApi.AuditCategoryDto.Authorization,
        AuditEventCategory.Commercial => PublicApi.AuditCategoryDto.Commercial,
        AuditEventCategory.Billing => PublicApi.AuditCategoryDto.Billing,
        AuditEventCategory.Licenses => PublicApi.AuditCategoryDto.Licenses,
        AuditEventCategory.Security => PublicApi.AuditCategoryDto.Security,
        _ => PublicApi.AuditCategoryDto.System,
    };

    private static PublicApi.AuditActorTypeDto Map(AuditEventActorType actorType) => actorType switch
    {
        AuditEventActorType.User => PublicApi.AuditActorTypeDto.User,
        AuditEventActorType.Process => PublicApi.AuditActorTypeDto.Process,
        _ => PublicApi.AuditActorTypeDto.System,
    };
}
