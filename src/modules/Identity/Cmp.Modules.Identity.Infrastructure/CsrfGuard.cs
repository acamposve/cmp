using Microsoft.AspNetCore.Http;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Defensas CSRF del flujo de sesión (Doc 16 §3.1 regla 4): los endpoints de
/// sesión (refresh, select/switch-context, logout) exigen la cabecera
/// <c>X-Requested-With</c>, que un formulario HTML cross-site no puede añadir
/// sin CORS. Ante su ausencia responden <c>403 csrf_origin_rejected</code>.
/// </summary>
public static class CsrfGuard
{
    /// <summary>Cabecera anti-CSRF esperada en peticiones XHR de la SPA.</summary>
    public const string HeaderName = "X-Requested-With";

    /// <summary>Valor esperado de la cabecera (identifica peticiones de la SPA).</summary>
    public const string ExpectedValue = "CMP-SPA";

    /// <summary>Código estable del error CSRF (Doc 16 §3.1 regla 4).</summary>
    public const string RejectedCode = "csrf_origin_rejected";

    /// <summary>
    /// Verifica la presencia y el valor de la cabecera anti-CSRF.
    /// Devuelve el resultado 403 RFC 9457 si falta o no coincide; null si es válida.
    /// </summary>
    public static IResult? Validate(HttpContext http)
    {
        var header = http.Request.Headers[HeaderName].ToString();
        if (string.Equals(header, ExpectedValue, StringComparison.Ordinal))
        {
            return null;
        }
        return Results.Problem(new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Type = "https://cmp.example/errors/csrf-origin-rejected",
            Title = "csrf_origin_rejected",
            Status = StatusCodes.Status403Forbidden,
            Detail = "Falta la cabecera anti-CSRF requerida para esta operación de sesión."
        });
    }
}
