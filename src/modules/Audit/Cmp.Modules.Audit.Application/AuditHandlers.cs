using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Audit.Domain;
using Cmp.Modules.Audit.PublicApi;
using MediatR;

namespace Cmp.Modules.Audit.Application;

/// <summary>
/// Handler de registro de auditoría (Doc 11 §6.1): sanitiza el payload (Doc 11 §3.1,
/// fail-closed), crea el agregado con hash encadenado y lo inserta append-only.
/// </summary>
public sealed class RecordAuditEntryCommandHandler(IAuditEntryWriter writer)
    : ICommandHandler<RecordAuditEntryCommand>
{
    public async Task<Result> Handle(RecordAuditEntryCommand command, CancellationToken cancellationToken)
    {
        var draft = command.Draft;
        var sanitizer = new AuditPayloadSanitizer();

        // Sanitización ANTES del hash: el hash cubre el estado ya sanitizado
        // (Doc 11 §3.1). Ante PII/datos restringidos la entrada NO se persiste.
        var before = sanitizer.Sanitize(draft.BeforeState, nameof(draft.BeforeState));
        var after = sanitizer.Sanitize(draft.AfterState, nameof(draft.AfterState));

        // El sequence_number y el previous_hash se resuelven dentro del advisory
        // lock en infraestructura (Doc 11 §2.4); el agregado se crea allí con el
        // encadenamiento real. Aquí solo se valida y se transfiere el draft.
        await writer.AppendAsync(Domain.AuditEntry.CreatePending(
            Map(draft.Category), Map(draft.ActorType), draft.ActorId, draft.CompanyId,
            draft.Operation, draft.Entity, draft.EntityId, before, after,
            new AuditOrigin(draft.Origin.IpAddress, draft.Origin.UserAgent, draft.Origin.Host),
            draft.CorrelationId), cancellationToken);

        return Result.Success();
    }

    private static AuditCategory Map(AuditCategoryDto category) => category switch
    {
        AuditCategoryDto.Identity => AuditCategory.Identity,
        AuditCategoryDto.Users => AuditCategory.Users,
        AuditCategoryDto.Authorization => AuditCategory.Authorization,
        AuditCategoryDto.Commercial => AuditCategory.Commercial,
        AuditCategoryDto.Billing => AuditCategory.Billing,
        AuditCategoryDto.Licenses => AuditCategory.Licenses,
        AuditCategoryDto.Security => AuditCategory.Security,
        AuditCategoryDto.System => AuditCategory.System,
        _ => AuditCategory.System,
    };

    private static AuditActorType Map(AuditActorTypeDto actorType) => actorType switch
    {
        AuditActorTypeDto.User => AuditActorType.User,
        AuditActorTypeDto.Process => AuditActorType.Process,
        _ => AuditActorType.System,
    };
}

/// <summary>
/// Handler de consulta paginada de auditoría (Doc 11 §6.1). La auto-auditoría del
/// acceso (Doc 11 §5) la realiza el endpoint, no la consulta (evita recursión).
/// </summary>
public sealed class QueryAuditEntriesQueryHandler(IAuditEntryReader reader)
    : IQueryHandler<QueryAuditEntriesQuery, AuditQueryResult>
{
    public async Task<Result<AuditQueryResult>> Handle(
        QueryAuditEntriesQuery query, CancellationToken cancellationToken)
    {
        var (items, total) = await reader.QueryAsync(query.Filter, cancellationToken);
        return Result.Success(new AuditQueryResult(items, query.Filter.Page, query.Filter.PageSize, total));
    }
}

/// <summary>
/// Handler de verificación de la cadena (Doc 11 §4.3): recorre la ventana mensual
/// en orden de secuencia, valida consecutividad estricta, encadenamiento
/// (PreviousHash_n == EntryHash_{n-1}) y recalcula cada EntryHash con la
/// serialización canónica. Se detiene en el primer bloque inválido.
/// </summary>
public sealed class VerifyAuditChainQueryHandler(IAuditEntryReader reader)
    : IQueryHandler<VerifyAuditChainQuery, ChainVerificationResult>
{
    public async Task<Result<ChainVerificationResult>> Handle(
        VerifyAuditChainQuery query, CancellationToken cancellationToken)
    {
        var entries = await reader.GetByMonthRangeAsync(query.FromMonth, query.ToMonth, cancellationToken);
        return Result.Success(AuditChainVerifier.Verify(entries));
    }
}
