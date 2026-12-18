using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Integrations.Application;
using Microsoft.AspNetCore.Http;

namespace Cmp.Api;

/// <summary>
/// Middleware de enforcement de capacidades M2M (Doc 09 §4.3.1, constitution
/// §11.3): verifica que la credencial M2M autenticada posea aprobada la capacidad
/// requerida por el endpoint. Denegación 403 capability_not_approved sin revelar
/// el catálogo (anti-enumeración). El resultado se audita (Doc 14).
/// </summary>
public sealed class CapabilityEnforcementMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // Propaga el principal M2M publicado por el handler (HttpContext.Items)
        // al AsyncLocal del módulo: los valores AsyncLocal seteados dentro del
        // handler de autenticación no fluyen de vuelta al pipeline del host.
        if (context.Items.TryGetValue(Cmp.Api.M2mAuthenticationHandler.PrincipalHttpContextItem, out var value)
            && value is M2mTokenPrincipal principal)
        {
            M2mContextFeature.Set(principal);
        }
        else
        {
            // Fail-closed entre requests: no arrastrar un principal M2M previo.
            M2mContextFeature.Clear();
        }

        var required = context.GetEndpoint()?.Metadata.GetMetadata<RequiredCapabilityAttribute>()?.CapabilityKey;
        if (required is null)
        {
            await next(context);
            return;
        }

        var m2mPrincipal = M2mContextFeature.CurrentPrincipal;
        if (m2mPrincipal is null)
        {
            // El endpoint exige M2M (Doc 09 §4): un JWT de usuario no basta.
            await Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "unauthorized",
                extensions: new Dictionary<string, object?> { ["code"] = "m2m_required" })
                .ExecuteAsync(context);
            return;
        }

        if (!m2mPrincipal.ApprovedCapabilities.Contains(required))
        {
            // 403 sin revelar el catálogo completo de capacidades (anti-enumeración).
            await Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "forbidden",
                detail: "La credencial M2M no tiene aprobada la capacidad requerida.",
                extensions: new Dictionary<string, object?> { ["code"] = "capability_not_approved" })
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
