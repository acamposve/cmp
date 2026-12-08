using Cmp.Modules.Audit.Application;
using Cmp.Modules.Audit.PublicApi;
using MediatR;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// Implementación del contrato público del módulo Audit (Doc 11 §6.1): escritura
/// append-only, consulta paginada de solo lectura y verificación de la cadena.
/// </summary>
public sealed class AuditApi(IMediator mediator) : IAuditApi
{
    public Task RecordAsync(PublicApi.AuditEntryDraft draft, CancellationToken ct = default)
        => mediator.Send(new RecordAuditEntryCommand(draft), ct);

    public async Task<AuditQueryResult> QueryAsync(AuditQueryFilter filter, CancellationToken ct = default)
    {
        var result = await mediator.Send(new QueryAuditEntriesQuery(filter), ct);
        return result.Value;
    }

    public async Task<ChainVerificationResult> VerifyChainAsync(
        DateOnly fromMonth, DateOnly toMonth, CancellationToken ct = default)
    {
        var result = await mediator.Send(new VerifyAuditChainQuery(fromMonth, toMonth), ct);
        return result.Value;
    }
}
