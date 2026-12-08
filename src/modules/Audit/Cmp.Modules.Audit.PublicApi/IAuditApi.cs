namespace Cmp.Modules.Audit.PublicApi;

/// <summary>
/// Contrato público del módulo Audit (Doc 11 §6.1): escritura append-only,
/// consulta paginada de solo lectura y verificación de la cadena criptográfica.
/// </summary>
public interface IAuditApi
{
    /// <summary>Registra una entrada de auditoría con encadenamiento criptográfico
    /// (append-only). Lanza AuditPiiViolationException si el payload contiene PII
    /// o datos restringidos (Doc 11 §3.1).</summary>
    Task RecordAsync(AuditEntryDraft draft, CancellationToken ct = default);

    /// <summary>Consulta paginada con filtros (categoría, actor, empresa, entidad,
    /// rango temporal). Exclusivo de CMP Admin (Doc 11 §6.1 regla 2).</summary>
    Task<AuditQueryResult> QueryAsync(AuditQueryFilter filter, CancellationToken ct = default);

    /// <summary>Verifica la integridad de la cadena en la ventana mensual indicada
    /// (inclusive), recalculando cada EntryHash con la serialización canónica
    /// (Doc 11 §4.3). Devuelve el primer bloque inválido, si existe.</summary>
    Task<ChainVerificationResult> VerifyChainAsync(
        DateOnly fromMonth, DateOnly toMonth, CancellationToken ct = default);
}
