using Cmp.BuildingBlocks.Application;

namespace Cmp.BuildingBlocks.Infrastructure;

/// <summary>
/// Implementación con <see cref="AsyncLocal{T}"/> del puerto de contexto multi-tenant
/// (Doc 03 §3.3): el contexto fluye con el flujo asíncrono y muere al finalizar el
/// request/unidad de trabajo. Nunca se comparte estado entre requests concurrentes.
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
