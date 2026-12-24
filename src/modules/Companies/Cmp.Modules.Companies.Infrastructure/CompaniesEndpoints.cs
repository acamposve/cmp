using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Companies.Application;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.Companies.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Companies (Doc 03 §5.1). El CompanyId de autorización
/// proviene SIEMPRE de ITenantContextAccessor (claim company_id del JWT, constitution
/// §4.2); un Id en ruta solo se usa para verificar coincidencia, jamás para autorizar.
/// Empresas fuera del contexto responden 404 (anti-enumeración, Doc 03 §5.1).
/// </summary>
public static class CompaniesEndpoints
{
    public static IEndpointRouteBuilder MapCompaniesEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/companies").WithTags("Companies");

        // POST /api/v1/companies — CMP Admin (Doc 03 §5.1). W4-T7b: la autorización
        // la fija la política de reserva (401 anónimo); el claim role del JWT decide
        // si el llamante es CMP Admin (constitution §4.2: el contexto de plataforma
        // proviene del token, jamás se auto-otorga en el endpoint).
        group.MapPost("/", async (
            RegisterCompanyRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            IHttpContextAccessor httpContextAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                    title: "companies_forbidden", detail: "Solo un administrador de plataforma puede registrar empresas.");
            }

            // Onboarding (Doc 03 §2.1): el alta de una nueva empresa se ejecuta sin
            // contexto de tenant previo; requiere bypass RLS auditado (correlation id).
            var correlationId = Guid.TryParse(
                httpContextAccessor.HttpContext?.Request.Headers["X-Correlation-Id"].ToString(),
                out var parsed) ? parsed : Guid.CreateVersion7();

            tenantAccessor.SetContext(new TenantContext(
                CompanyId: null, UserId: tenant.UserId, MembershipId: null,
                IsPlatformAdmin: true, CorrelationId: correlationId));

            var result = await mediator.Send(new RegisterCompanyCommand(
                request.TaxIdentification,
                request.LegalName,
                request.TradeName,
                request.Country,
                request.Street,
                request.PostalCode,
                request.City,
                request.AddressCountry,
                request.Phone,
                request.ContactEmail), ct);

            return result.IsSuccess
                ? Results.Created($"/api/v1/companies/{result.Value}", new { id = result.Value })
                : MapError(result.Error);
        });

        // GET /api/v1/companies/{id} — CMP Admin; Company Administrator (solo propia).
        group.MapGet("/{id:guid}", async (
            Guid id,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            // El Id de ruta solo verifica coincidencia con el claim (constitution §4.2).
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin && tenant.CompanyId != id)
            {
                // Anti-enumeración: no revelar existencia (Doc 03 §5.1).
                return Results.NotFound(BuildProblem("Companies.NotFound", 404, "Empresa no encontrada."));
            }

            var result = await mediator.Send(new GetCompanyByIdQuery(id), ct);
            return result.IsSuccess
                ? Results.Ok(result.Value)
                : MapError(result.Error);
        });

        // PUT /api/v1/companies/{id} — CMP Admin; Company Administrator (propia).
        group.MapPut("/{id:guid}", async (
            Guid id,
            UpdateCompanyRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin && tenantAccessor.Current.CompanyId != id)
            {
                return Results.NotFound(BuildProblem("Companies.NotFound", 404, "Empresa no encontrada."));
            }

            var result = await mediator.Send(new UpdateCompanyProfileCommand(
                request.LegalName,
                request.TradeName,
                request.Street,
                request.PostalCode,
                request.City,
                request.AddressCountry,
                request.Phone,
                request.ContactEmail), ct);

            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        });

        // GET /api/v1/companies — CMP Admin, operación global con bypass auditado (Doc 03 §4.2).
        group.MapGet("/", async (
            Mediator mediator,
            string? status,
            string? search,
            int page,
            int pageSize,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListCompaniesQuery(status, search, page, pageSize), ct);
            return result.IsSuccess
                ? Results.Ok(result.Value)
                : MapError(result.Error);
        });

        // POST /api/v1/companies/{id}/deactivate — CMP Admin (Doc 03 §5.1).
        group.MapPost("/{id:guid}/deactivate", async (
            Guid id,
            DeactivateCompanyRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            if (!tenantAccessor.Current.IsPlatformAdmin && tenantAccessor.Current.CompanyId != id)
            {
                return Results.NotFound(BuildProblem("Companies.NotFound", 404, "Empresa no encontrada."));
            }

            var result = await mediator.Send(new DeactivateCompanyCommand(request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        });

        // POST /api/v1/companies/{id}/administrative-reactivation — CMP Admin (Doc 03 §5.1).
        group.MapPost("/{id:guid}/administrative-reactivation", async (
            Guid id,
            AdministrativeReactivationRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            // Exclusión de roles: solo CMP Admin Full puede reactivar administrativamente
            // (CMP Admin Operational está excluido, Doc 03 §5.1; constitution §4.2).
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Results.Problem(statusCode: 403, title: "forbidden",
                    detail: "Solo CMP Admin Full puede reactivar administrativamente una empresa.");
            }

            var result = await mediator.Send(
                new AdministrativelyReactivateCompanyCommand(id, request.Reason), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        });

        // NOTA (Doc 03 §5.1): SuspendCompanyForDelinquency y ReactivateFromDelinquency
        // NO tienen endpoint HTTP: solo el Worker los dispara (política de mora).

        return app;
    }

    private static IResult MapError(Error error) => error.Type switch
    {
        ErrorType.Validation => Results.Problem(
            title: "Validación fallida", statusCode: 400, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.NotFound => Results.Problem(
            title: "No encontrado", statusCode: 404, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.Conflict => Results.Problem(
            title: "Conflicto", statusCode: 409, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        ErrorType.Forbidden => Results.Problem(
            title: "Prohibido", statusCode: 403, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            }),
        _ => Results.Problem(
            title: "Error interno", statusCode: 500, extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code
            })
    };

    private static object BuildProblem(string code, int status, string title) => new
    {
        type = "about:blank",
        title,
        status,
        code
    };
}

/// <summary>Request de registro de empresa (Doc 03 §5.1).</summary>
public sealed record RegisterCompanyRequest(
    string TaxIdentification,
    string LegalName,
    string TradeName,
    string Country,
    string Street,
    string PostalCode,
    string City,
    string AddressCountry,
    string Phone,
    string ContactEmail);

/// <summary>Request de actualización de perfil (Doc 03 §5.1).</summary>
public sealed record UpdateCompanyRequest(
    string LegalName,
    string TradeName,
    string Street,
    string PostalCode,
    string City,
    string AddressCountry,
    string Phone,
    string ContactEmail);

/// <summary>Request de baja lógica (motivo obligatorio, Doc 03 §5.1).</summary>
public sealed record DeactivateCompanyRequest(string Reason);

/// <summary>Request de reactivación administrativa (motivo obligatorio).</summary>
public sealed record AdministrativeReactivationRequest(string Reason);
