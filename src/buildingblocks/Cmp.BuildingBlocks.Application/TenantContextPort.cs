namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Contexto multi-tenant de la operación en curso (Doc 03 §4.1). Su fuente única de
/// verdad es el claim company_id del JWT contextual (constitution §4.2); en el Worker
/// se fija por unidad de trabajo a partir del mensaje procesado (Doc 03 §4.3).
/// </summary>
/// <param name="CompanyId">Empresa del contexto; null solo para operaciones globales de plataforma.</param>
/// <param name="UserId">Usuario autenticado, si aplica.</param>
/// <param name="MembershipId">Membresía activa (empresa+usuario) del JWT contextual.</param>
/// <param name="IsPlatformAdmin">True solo si el JWT tiene el claim de CMP Admin y el endpoint está en la lista blanca (Doc 03 §4.2).</param>
/// <param name="CorrelationId">Correlación de la operación (Doc 09 §6.3, UUID v7).</param>
public sealed record TenantContext(
    Guid? CompanyId,
    Guid? UserId,
    Guid? MembershipId,
    bool IsPlatformAdmin,
    Guid CorrelationId)
{
    /// <summary>Contexto vacío fail-closed: sin empresa y sin bypass (Doc 03 §4.1, capa 2).</summary>
    public static readonly TenantContext Empty = new(null, null, null, false, Guid.Empty);
}

/// <summary>
/// Acceso al contexto multi-tenant de la operación en curso. Puerto de Application:
/// la implementación (AsyncLocal, sin estado compartido entre requests) vive en
/// Infrastructure (Doc 03 §3.3).
/// </summary>
public interface ITenantContextAccessor
{
    /// <summary>Contexto actual; <see cref="TenantContext.Empty"/> si nadie lo fijó (fail-closed).</summary>
    TenantContext Current { get; }

    /// <summary>Fija el contexto para el flujo asíncrono en curso (middleware o unidad de trabajo del Worker).</summary>
    void SetContext(TenantContext tenantContext);

    /// <summary>Restaura el contexto previo; devuelve el que estaba fijado.</summary>
    TenantContext Clear();
}
