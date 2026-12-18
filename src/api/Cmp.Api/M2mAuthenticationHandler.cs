using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Integrations.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cmp.Api;

/// <summary>
/// Handler de autenticación M2M (Modo 2/3, Doc 09 §4): resuelve la identidad del
/// producto satélite desde (a) token M2M opaco (Bearer) o (b) Basic
/// ClientId/ClientSecret, y la publica en M2mContextFeature. No emite Principal
/// de usuario: la identidad humana llega por el JWT contextual (Modo 3,
/// X-CMP-User-Context) validado por el esquema Bearer existente.
/// </summary>
public sealed class M2mAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "M2m";
    public const string UserContextHeader = "X-CMP-User-Context";

    /// <summary>Clave de HttpContext.Items donde el handler publica el principal M2M.</summary>
    public const string PrincipalHttpContextItem = "Cmp.M2m.Principal";

    private IServiceProvider RequestServices => Context.RequestServices!;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Fail-closed entre requests (Doc 03 §4.1).
        Context.Items.Remove(PrincipalHttpContextItem);

        var authorization = Request.Headers.Authorization.FirstOrDefault();
        var userContext = Request.Headers["X-CMP-User-Context"].FirstOrDefault();

        // Modo 3 dual: M2M (token opaco) + JWT contextual simultáneos (Doc 09 §4.1).
        if (!string.IsNullOrEmpty(userContext))
        {
            return await HandleDualAsync(authorization, userContext);
        }

        if (string.IsNullOrEmpty(authorization))
        {
            return AuthenticateResult.NoResult();
        }

        // Modo 2: token M2M opaco (Bearer) o Basic ClientId/ClientSecret.
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization["Bearer ".Length..].Trim();
            var principal = await ResolveTokenPrincipalAsync(token);
            return principal is null
                ? AuthenticateResult.Fail("Token M2M inválido o expirado.")
                : Success(principal, "m2m-token");
        }

        if (authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            var (clientId, secret) = ParseBasic(authorization);
            if (clientId is null || secret is null)
            {
                return AuthenticateResult.Fail("Cabecera Basic malformada.");
            }

            var api = RequestServices.GetRequiredService<Cmp.Modules.Integrations.PublicApi.IIntegrationsApi>();
            if (!await api.ValidateSecretAsync(clientId, secret, Context.RequestAborted))
            {
                return AuthenticateResult.Fail("Credenciales M2M inválidas.");
            }

            var summary = await api.GetByClientIdAsync(clientId, Context.RequestAborted);
            if (summary is null)
            {
                return AuthenticateResult.Fail("Credenciales M2M inválidas.");
            }

            var m2mPrincipal = new M2mTokenPrincipal(
                summary.Id, summary.ProductId, summary.ClientId, summary.ApprovedCapabilities);
            Context.Items[PrincipalHttpContextItem] = m2mPrincipal;
            return Success(m2mPrincipal, "m2m-basic");
        }

        return AuthenticateResult.NoResult();
    }

    /// <summary>
    /// Modo 3 (Doc 09 §4.1): valida AMBAS identidades simultáneamente. Si cualquiera
    /// falla, el request se rechaza (401). El company_id del JWT contextual debe
    /// coincidir con el recurso (aislamiento, Doc 03 §5.1) — verificado por endpoint.
    /// </summary>
    private async Task<AuthenticateResult> HandleDualAsync(string? authorization, string userContext)
    {
        // 1) Identidad M2M: token opaco en Authorization: Bearer.
        M2mTokenPrincipal? m2m = null;
        if (!string.IsNullOrEmpty(authorization)
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            m2m = await ResolveTokenPrincipalAsync(authorization["Bearer ".Length..].Trim());
        }

        if (m2m is null)
        {
            return AuthenticateResult.Fail("Modo 3 exige identidad M2M válida (Doc 09 §4.1).");
        }

        // 2) JWT contextual del usuario: X-CMP-User-Context: Bearer <jwt>.
        var jwt = userContext.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? userContext["Bearer ".Length..].Trim()
            : userContext;
        if (string.IsNullOrEmpty(jwt))
        {
            return AuthenticateResult.Fail("Modo 3 exige JWT contextual válido (Doc 09 §4.1).");
        }

        // Validación del JWT contextual con los mismos parámetros del esquema
        // Bearer (JWKS de Identity, Doc 04 §4.2): firma ES256, iss, aud y vida.
        var jwtHandler = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler();
        var jwksProvider = RequestServices.GetRequiredService<Cmp.Modules.Identity.Application.IJwksProvider>();
        var jwksJson = await jwksProvider.GetJwksJsonAsync(Context.RequestAborted);
        var validationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidIssuer = "cmp-platform",
            ValidAudience = "cmp-products",
            IssuerSigningKeys = new Microsoft.IdentityModel.Tokens.JsonWebKeySet(jwksJson).GetSigningKeys(),
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidAlgorithms = ["ES256"],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        var tokenResult = await jwtHandler.ValidateTokenAsync(jwt, validationParameters);
        if (!tokenResult.IsValid || tokenResult.Claims is not { } tokenClaims)
        {
            return AuthenticateResult.Fail("JWT contextual inválido (Modo 3, Doc 09 §4.1).");
        }

        var userId = tokenClaims.TryGetValue("sub", out var subValue)
            && Guid.TryParse(subValue?.ToString(), out var parsedSub) ? parsedSub : Guid.Empty;
        var companyId = tokenClaims.TryGetValue("company_id", out var companyValue)
            && Guid.TryParse(companyValue?.ToString(), out var parsedCompany) ? parsedCompany : (Guid?)null;
        if (userId == Guid.Empty)
        {
            return AuthenticateResult.Fail("JWT contextual inválido (Modo 3, Doc 09 §4.1).");
        }

        Context.Items[PrincipalHttpContextItem] = m2m;

        // El principal del request es el USUARIO (permisos efectivos, Doc 05);
        // la identidad M2M queda auditada vía M2mContextFeature (Doc 14).
        var claims = new List<Claim>
        {
            new("sub", userId.ToString()),
            new("m2m_client_id", m2m.ClientId),
            new("m2m_product_id", m2m.ProductId.ToString()),
        };
        if (companyId is { } resolvedCompanyId)
        {
            claims.Add(new Claim("company_id", resolvedCompanyId.ToString()));
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    private async Task<M2mTokenPrincipal?> ResolveTokenPrincipalAsync(string token)
    {
        var tokenService = RequestServices.GetRequiredService<M2mTokenService>();
        return await tokenService.ResolveTokenAsync(token, Context.RequestAborted);
    }

    private AuthenticateResult Success(M2mTokenPrincipal principal, string authType)
    {
        Context.Items[PrincipalHttpContextItem] = principal;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, principal.ClientId),
            new("m2m_client_id", principal.ClientId),
            new("m2m_product_id", principal.ProductId.ToString()),
        };
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    private static (string? ClientId, string? Secret) ParseBasic(string header)
    {
        try
        {
            var decoded = Convert.FromBase64String(header["Basic ".Length..]);
            var parts = Encoding.UTF8.GetString(decoded).Split(':', 2);
            return parts.Length == 2 ? (parts[0], parts[1]) : (null, null);
        }
        catch (FormatException)
        {
            return (null, null);
        }
    }
}
