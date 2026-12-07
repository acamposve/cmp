namespace Cmp.BuildingBlocks.Infrastructure;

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
/// Acceso al contexto multi-tenant de la operación en curso. La implementación por
/// defecto usa AsyncLocal: sin estado compartido entre requests (Doc 03 §3.3).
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

/// <summary>
/// Implementación con <see cref="AsyncLocal{T}"/>: el contexto fluye con el flujo
/// asíncrono y muere al finalizar el request/unidad de trabajo. Nunca se comparte
/// estado entre requests concurrentes (Doc 03 §3.3).
/// </summary>
public sealed class AsyncLocalTenantContextAccessor : ITenantContextAccessor
{
    private static readonly AsyncLocal<TenantContext?> CurrentScope = new();

    public TenantContext Current => CurrentScope.Value ?? TenantContext.Empty;

    public void SetContext(TenantContext tenantContext) => CurrentScope.Value = tenantContext;

    public TenantContext Clear()
    {
        var previous = Current;
        CurrentScope.Value = null;
        return previous;
    }
}
