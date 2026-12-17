using Cmp.BuildingBlocks.Application;

namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Feature de contexto M2M resuelto por el pipeline de autenticación (Doc 09 §4.3):
/// el handler de autenticación M2M (Modo 2/3) lo publica en HttpContext.Features y
/// el enforcement de capacidades / endpoints lo consumen. Vive en Application para
/// que Infrastructure y el host compartan el mismo tipo sin acoplarse.
/// </summary>
public static class M2mContextFeature
{
    private static readonly AsyncLocal<M2mTokenPrincipal?> Current = new();

    /// <summary>Principal M2M del request actual; null si no autenticó por M2M.</summary>
    public static M2mTokenPrincipal? CurrentPrincipal
    {
        get => Current.Value;
        private set => Current.Value = value;
    }

    /// <summary>Producto del principal M2M del request; null si no hay contexto M2M.</summary>
    public static Guid? CurrentProductId(ITenantContextAccessor accessor) =>
        Current.Value?.ProductId;

    /// <summary>Publica el principal M2M resuelto (invocado por el handler de autenticación).</summary>
    public static void Set(M2mTokenPrincipal principal) => Current.Value = principal;

    /// <summary>Limpia el contexto (fail-closed entre requests, Doc 03 §4.1).</summary>
    public static void Clear() => Current.Value = null;
}
