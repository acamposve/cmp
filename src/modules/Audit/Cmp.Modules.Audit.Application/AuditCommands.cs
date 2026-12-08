using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Audit.PublicApi;
using MediatR;

namespace Cmp.Modules.Audit.Application;

/// <summary>Comando de registro de auditoría (append-only, Doc 11 §6.1).</summary>
public sealed record RecordAuditEntryCommand(PublicApi.AuditEntryDraft Draft) : ICommand;

/// <summary>Consulta paginada de entradas de auditoría (solo lectura, Doc 11 §6.1).</summary>
public sealed record QueryAuditEntriesQuery(AuditQueryFilter Filter)
    : IQuery<Cmp.Modules.Audit.PublicApi.AuditQueryResult>;

/// <summary>Verificación de la cadena criptográfica en una ventana mensual (Doc 11 §4.3).</summary>
public sealed record VerifyAuditChainQuery(DateOnly FromMonth, DateOnly ToMonth)
    : IQuery<ChainVerificationResult>;

/// <summary>Repositorio de solo lectura sobre las entradas de auditoría (Doc 11 §6.1).</summary>
public interface IAuditEntryReader
{
    Task<(IReadOnlyList<AuditEntryDto> Items, long Total)> QueryAsync(
        AuditQueryFilter filter, CancellationToken ct = default);

    /// <summary>Devuelve las entradas de la ventana mensual (inclusive) ordenadas por
    /// secuencia, para la verificación de la cadena (Doc 11 §4.3).</summary>
    Task<IReadOnlyList<AuditEntryDto>> GetByMonthRangeAsync(
        DateOnly fromMonth, DateOnly toMonth, CancellationToken ct = default);
}

/// <summary>
/// Orquestador de escritura de auditoría (Doc 11 §6.1): aplica el sanitizador
/// obligatorio (Doc 11 §3.1) ANTES de calcular el hash y delega la inserción
/// append-only al repositorio de infraestructura.
/// </summary>
public interface IAuditEntryWriter
{
    /// <summary>Inserta la entrada con encadenamiento. El sequence_number y el
    /// previous_hash se resuelven dentro del advisory lock (Doc 11 §2.4).</summary>
    Task<Guid> AppendAsync(Domain.AuditEntry entry, CancellationToken ct = default);
}
