using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.Application;
using Cmp.Modules.Identity.Application.Handlers;
using Cmp.Modules.Identity.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Identity.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Identity (Doc 04 §6.1): login, selección/cambio de
/// contexto, MFA, refresh, logout, recuperación de contraseña, invitaciones,
/// sesiones, break-glass y JWKS. Errores como RFC 9457 (Problem Details).
/// </summary>
public static class IdentityEndpoints
{
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth").WithTags("Identity", "Auth");

        MapAuthEndpoints(auth);
        MapInvitationEndpoints(app);
        MapSessionEndpoints(app);
        MapJwksEndpoint(app);

        // POST /api/v1/users — registro de usuario global (Doc 04 §2.1).
        app.MapPost("/api/v1/users", async (RegisterUserRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new RegisterGlobalUserCommand(request.Email, request.DisplayName, request.Password), ct);
            return result.IsSuccess ? Results.Created($"/api/v1/users/{result.Value}", new { userId = result.Value }) : MapError(result.Error);
        })
        .WithName("registerGlobalUser")
        .AllowAnonymous();

        return app;
    }

    private static void MapAuthEndpoints(IEndpointRouteBuilder app)
    {
        // El parámetro ya es el grupo /api/v1/auth (creado en MapIdentityEndpoints):
        // no se vuelve a anidar el prefijo.
        var auth = app;

        auth.MapPost("/login", async (
            HttpContext http,
            LoginRequest request,
            MediatR.IMediator mediator,
            ITenantContextAccessor tenantAccessor,
            IHttpContextAccessor httpContextAccessor,
            CancellationToken ct) =>
        {
            // Login global (Doc 04 §6.1): operación sin contexto de empresa. Se
            // ejecuta con bypass RLS auditado para leer las membresías del usuario
            // (la validación de estado de empresa ocurre después, por negocio).
            var correlationId = Guid.TryParse(
                httpContextAccessor.HttpContext?.Request.Headers["X-Correlation-Id"].ToString(),
                out var parsed) ? parsed : Guid.CreateVersion7();

            tenantAccessor.SetContext(new TenantContext(
                CompanyId: null, UserId: null, MembershipId: null,
                IsPlatformAdmin: true, CorrelationId: correlationId));

            var result = await mediator.Send(new LoginCommand(request.Email, request.Password, request.CompanyId), ct);
            if (!result.IsSuccess)
            {
                return MapError(result.Error);
            }
            // Cookie HttpOnly del refresh token (Doc 16 §3.1 regla 2): jamás
            // accesible por JavaScript; la SPA la usa con credentials: 'include'.
            if (result.Value.RefreshToken is { } refreshToken && result.Value.ExpiresAtUtc is { } expiresAt)
            {
                RefreshCookie.Set(http, refreshToken, expiresAt);
            }
            return Results.Ok(result.Value);
        })
        .WithName("login")
        .WithSummary("Autenticación de usuario humano y emisión de tokens (Doc 04 §4.1).")
        .AllowAnonymous();

        auth.MapPost("/select-context", async (
            HttpContext http,
            SelectContextRequest request,
            MediatR.IMediator mediator,
            ITenantContextAccessor tenantAccessor,
            IHttpContextAccessor httpContextAccessor,
            CancellationToken ct) =>
        {
            if (CsrfGuard.Validate(http) is { } selectCsrfProblem)
            {
                return selectCsrfProblem;
            }
            // Selección de contexto (Doc 04 §6.2): valida la membresía activa del
            // usuario en la empresa objetivo; requiere bypass RLS auditado para leer
            // las membresías del usuario (operación de sesión, no de tenant).
            var correlationId = Guid.TryParse(
                httpContextAccessor.HttpContext?.Request.Headers["X-Correlation-Id"].ToString(),
                out var parsed) ? parsed : Guid.CreateVersion7();

            tenantAccessor.SetContext(new TenantContext(
                CompanyId: null, UserId: null, MembershipId: null,
                IsPlatformAdmin: true, CorrelationId: correlationId));

            var result = await mediator.Send(new SelectContextCommand(request.SessionId, request.CompanyId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("selectContext");

        auth.MapPost("/switch-context", async (
            HttpContext http,
            SelectContextRequest request,
            MediatR.IMediator mediator,
            ITenantContextAccessor tenantAccessor,
            IHttpContextAccessor httpContextAccessor,
            CancellationToken ct) =>
        {
            if (CsrfGuard.Validate(http) is { } switchCsrfProblem)
            {
                return switchCsrfProblem;
            }
            // Cambio de contexto (Doc 04 §6.2): valida la membresía activa del usuario
            // en la empresa objetivo; requiere bypass RLS auditado para leer las
            // membresías del usuario (operación de sesión, no de tenant).
            var correlationId = Guid.TryParse(
                httpContextAccessor.HttpContext?.Request.Headers["X-Correlation-Id"].ToString(),
                out var parsed) ? parsed : Guid.CreateVersion7();

            tenantAccessor.SetContext(new TenantContext(
                CompanyId: null, UserId: null, MembershipId: null,
                IsPlatformAdmin: true, CorrelationId: correlationId));

            var result = await mediator.Send(new SwitchContextCommand(request.SessionId, request.CompanyId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("switchContext");

        auth.MapPost("/mfa/verify", async (VerifyMfaRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new VerifyMfaCommand(request.SessionId, request.FactorType, request.Code), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("verifyMfa");

        auth.MapPost("/mfa/enroll", async (EnrollMfaRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new EnrollMfaCommand(
                request.UserId, request.FactorType, request.TotpCode, request.WebAuthnAttestation, request.EmailCode), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("enrollMfa");

        auth.MapPost("/refresh", async (HttpContext http, RefreshRequest? request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            // Defensa CSRF (Doc 16 §3.1 regla 4): un formulario cross-site no
            // puede añadir X-Requested-With sin CORS.
            if (CsrfGuard.Validate(http) is { } csrfProblem)
            {
                return csrfProblem;
            }

            // El refresh token llega por la cookie HttpOnly (Doc 16 §3.1 regla 2);
            // el cuerpo se acepta como fallback para clientes no-navegador.
            var refreshToken = RefreshCookie.Read(http) ?? request?.RefreshToken;
            if (string.IsNullOrEmpty(refreshToken))
            {
                return Results.Problem(new Microsoft.AspNetCore.Mvc.ProblemDetails
                {
                    Title = "refresh_token_missing",
                    Status = StatusCodes.Status400BadRequest,
                    Detail = "No se recibió el refresh token (cookie o cuerpo)."
                });
            }

            var result = await mediator.Send(new RefreshTokenCommand(refreshToken), ct);
            if (!result.IsSuccess)
            {
                RefreshCookie.Delete(http);
                return MapError(result.Error);
            }
            RefreshCookie.Set(http, result.Value.RefreshToken, result.Value.ExpiresAtUtc);
            return Results.Ok(result.Value);
        })
        .WithName("refreshToken")
        .AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext http, LogoutRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            if (CsrfGuard.Validate(http) is { } csrfProblem)
            {
                return csrfProblem;
            }
            var result = await mediator.Send(new LogoutCommand(request.SessionId), ct);
            RefreshCookie.Delete(http);
            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        })
        .WithName("logout");

        auth.MapPost("/password-recovery", async (PasswordRecoveryRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new PasswordRecoveryCommand(request.Email), ct);
            // Respuesta neutra 202 (Doc 04 §5.2): no revela si el email existe.
            return Results.Accepted();
        })
        .WithName("passwordRecovery")
        .AllowAnonymous();

        auth.MapPost("/password-reset", async (ResetPasswordRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ResetPasswordCommand(request.Token, request.NewPassword), ct);
            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        })
        .WithName("passwordReset")
        .AllowAnonymous();

        auth.MapPost("/break-glass", async (BreakGlassRequest request, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new BreakGlassLoginCommand(request.SecretHalf1, request.SecretHalf2), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("breakGlassLogin")
        .AllowAnonymous();
    }

    private static void MapInvitationEndpoints(IEndpointRouteBuilder app)
    {
        var invitations = app.MapGroup("/api/v1/invitations");

        invitations.MapPost("/", async (
            CreateInvitationRequest request,
            MediatR.IMediator mediator,
            ITenantContextAccessor tenantAccessor,
            IHttpContextAccessor httpContextAccessor,
            CancellationToken ct) =>
        {
            // Invitación inicial de onboarding (Doc 04 §5.1): si el request no lleva
            // token contextual de la empresa, se ejecuta con bypass RLS auditado.
            if (tenantAccessor.Current.CompanyId is null && !tenantAccessor.Current.IsPlatformAdmin)
            {
                var correlationId = Guid.TryParse(
                    httpContextAccessor.HttpContext?.Request.Headers["X-Correlation-Id"].ToString(),
                    out var parsed) ? parsed : Guid.CreateVersion7();

                tenantAccessor.SetContext(new TenantContext(
                    CompanyId: request.CompanyId, UserId: null, MembershipId: null,
                    IsPlatformAdmin: false, CorrelationId: correlationId));
            }

            var result = await mediator.Send(new CreateInvitationCommand(request.CompanyId, request.Email, request.Role), ct);
            return result.IsSuccess ? Results.Created($"/api/v1/invitations/{result.Value.InvitationId}", result.Value) : MapError(result.Error);
        })
        .WithName("createInvitation");

        invitations.MapPost("/accept", async (
            AcceptInvitationRequest request,
            MediatR.IMediator mediator,
            ITenantContextAccessor tenantAccessor,
            IHttpContextAccessor httpContextAccessor,
            CancellationToken ct) =>
        {
            // Onboarding anónimo (Doc 04 §5.1): el token opaco es la credencial. El
            // acceso a la invitación requiere bypass RLS auditado con correlation id.
            var correlationId = Guid.TryParse(
                httpContextAccessor.HttpContext?.Request.Headers["X-Correlation-Id"].ToString(),
                out var parsed) ? parsed : Guid.CreateVersion7();

            tenantAccessor.SetContext(new TenantContext(
                CompanyId: null, UserId: null, MembershipId: null,
                IsPlatformAdmin: true, CorrelationId: correlationId));

            var result = await mediator.Send(new AcceptInvitationCommand(request.Token, request.Password, request.DisplayName), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("acceptInvitation")
        .AllowAnonymous();

        invitations.MapDelete("/{id:guid}", async (Guid id, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new CancelInvitationCommand(id), ct);
            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        })
        .WithName("cancelInvitation");
    }

    private static void MapSessionEndpoints(IEndpointRouteBuilder app)
    {
        var sessions = app.MapGroup("/api/v1/sessions");

        sessions.MapGet("/", async (Guid userId, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListSessionsQuery(userId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        })
        .WithName("listSessions");

        sessions.MapDelete("/{id:guid}", async (Guid id, MediatR.IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new RevokeSessionCommand(Guid.Empty, id), ct);
            return result.IsSuccess ? Results.NoContent() : MapError(result.Error);
        })
        .WithName("revokeSession");
    }

    private static void MapJwksEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/.well-known/jwks.json", async (IJwksProvider jwks, CancellationToken ct) =>
        {
            var json = await jwks.GetJwksJsonAsync(ct);
            return Results.Text(json, "application/json", statusCode: 200);
        })
        .WithName("jwks")
        .AllowAnonymous();
    }

    /// <summary>Mapeo de Error a RFC 9457 (Doc 04 §6.1): 400/401/403/404/409.</summary>
    internal static IResult MapError(Error error) => error.Type switch
    {
        ErrorType.Validation => Results.Problem(statusCode: 400, title: error.Code, detail: error.Message),
        ErrorType.NotFound => Results.Problem(statusCode: 404, title: error.Code, detail: error.Message),
        ErrorType.Conflict => Results.Problem(statusCode: 409, title: error.Code, detail: error.Message),
        ErrorType.Unauthorized => Results.Problem(statusCode: 401, title: error.Code, detail: error.Message),
        ErrorType.Forbidden => Results.Problem(statusCode: 403, title: error.Code, detail: error.Message),
        _ => Results.Problem(statusCode: 500, title: "internal_error", detail: "Error interno del servicio.")
    };
}

// ==== Request DTOs de los endpoints (Doc 04 §6.1) ====

public sealed record LoginRequest(string Email, string Password, Guid? CompanyId);

public sealed record SelectContextRequest(Guid SessionId, Guid CompanyId);

public sealed record VerifyMfaRequest(Guid SessionId, string FactorType, string Code);

public sealed record EnrollMfaRequest(Guid UserId, string FactorType, string? TotpCode, string? WebAuthnAttestation, string? EmailCode);

public sealed record RefreshRequest(string RefreshToken);

public sealed record LogoutRequest(Guid SessionId);

public sealed record PasswordRecoveryRequest(string Email);

public sealed record ResetPasswordRequest(string Token, string NewPassword);

public sealed record BreakGlassRequest(string SecretHalf1, string SecretHalf2);

public sealed record RegisterUserRequest(string Email, string DisplayName, string Password);

public sealed record CreateInvitationRequest(Guid CompanyId, string Email, string Role);

public sealed record AcceptInvitationRequest(string Token, string Password, string DisplayName);
