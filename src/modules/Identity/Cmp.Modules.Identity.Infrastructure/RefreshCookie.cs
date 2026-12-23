using Microsoft.AspNetCore.Http;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Cookie HttpOnly del refresh token (Doc 16 §3.1 regla 2, Doc 04 §2.3):
/// <c>HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth</c>. El token de
/// refresco jamás es accesible por JavaScript; la SPA lo usa implícitamente
/// con <c>credentials: 'include'</c> y la cabecera anti-CSRF.
/// </summary>
public static class RefreshCookie
{
    /// <summary>Nombre de la cookie de refresh.</summary>
    public const string CookieName = "cmp_refresh";

    /// <summary>Ruta restringida de la cookie (solo endpoints de sesión).</summary>
    public const string CookiePath = "/api/v1/auth";

    /// <summary>Añade la cookie HttpOnly del refresh token a la respuesta.</summary>
    public static void Set(HttpContext http, string refreshToken, DateTimeOffset expiresAtUtc)
    {
        http.Response.Cookies.Append(CookieName, refreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            Expires = expiresAtUtc
        });
    }

    /// <summary>Lee el refresh token de la cookie (o null si no está presente).</summary>
    public static string? Read(HttpContext http)
        => http.Request.Cookies.TryGetValue(CookieName, out var value) ? value : null;

    /// <summary>Elimina la cookie de refresh (logout o expiración de sesión).</summary>
    public static void Delete(HttpContext http)
    {
        http.Response.Cookies.Delete(CookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath
        });
    }
}
