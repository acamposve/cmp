using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.BillingDocuments.Application;
using Cmp.Modules.BillingDocuments.Domain;
using Cmp.Modules.BillingDocuments.PublicApi;
using Cmp.Modules.Companies.PublicApi;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Mediator = MediatR.IMediator;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>
/// Endpoints REST del módulo BillingDocuments (Doc 08 §7.3). Registro, pago y
/// anulación: CMP Admin (IsPlatformAdmin, claim role=CMP Admin Full). Anulación
/// de factura Paid exige confirmación administrativa especial (I-4). Lectura:
/// propias para la empresa; todas para CMP Admin. Mensajes de error en español
/// (constitution §23.1) con gobernanza RFC 9457 (Doc 09 §6).
/// </summary>
public static class BillingDocumentsEndpoints
{
    public static IEndpointRouteBuilder MapBillingDocumentsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing-documents").WithTags("BillingDocuments");

        // GET /api/v1/billing-documents — listado (propias; todas para CMP Admin).
        group.MapGet("/", async (Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListInvoicesQuery(null), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/billing-documents/{id}.
        group.MapGet("/{id:guid}", async (Guid id, Mediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetInvoiceByIdQuery(id), ct);
            return result.Value is null
                ? Results.Problem(statusCode: 404, title: "not_found",
                    extensions: new Dictionary<string, object?> { ["code"] = "BillingDocuments.NotFound" })
                : Results.Ok(result.Value);
        }).RequireAuthorization();

        // POST /api/v1/billing-documents — registro de factura externa (CMP Admin).
        group.MapPost("/", async (
            RegisterInvoiceRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "billing.invoices.register");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new RegisterInvoiceCommand(
                tenantAccessor.Current.UserId ?? Guid.Empty,
                request.CompanyId,
                request.ExternalDocumentRef,
                request.IssuedAt,
                request.DueAt,
                request.Items.Select(i => new InvoiceItemData(
                    i.SubscriptionId, i.ModuleId, i.CoverageStartAt, i.CoverageEndAt)).ToList()), ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/billing-documents/{result.Value}", new { id = result.Value })
                : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/billing-documents/{id}/mark-as-paid — CMP Admin (constitution §9.3).
        group.MapPost("/{id:guid}/mark-as-paid", async (
            Guid id,
            MarkInvoiceAsPaidRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "billing.invoices.mark-as-paid");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new MarkInvoiceAsPaidCommand(
                id, request.PaidAt, tenantAccessor.Current.UserId ?? Guid.Empty), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/billing-documents/{id}/void — anulación (constitution §9.4).
        group.MapPost("/{id:guid}/void", async (
            Guid id,
            VoidInvoiceRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "billing.invoices.void");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new VoidInvoiceCommand(
                id, request.Reason, tenantAccessor.Current.UserId ?? Guid.Empty,
                request.SpecialAdministrativeConfirmation), ct);
            return result.IsSuccess ? Results.Ok() : MapError(result.Error);
        }).RequireAuthorization();

        // POST /api/v1/billing-documents/{id}/replace — factura de reemplazo (constitution §9.4).
        group.MapPost("/{id:guid}/replace", async (
            Guid id,
            ReplaceInvoiceRequest request,
            Mediator mediator,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var forbidden = EnsurePlatformAdmin(tenantAccessor, "billing.invoices.replace");
            if (forbidden is not null)
            {
                return forbidden;
            }

            var result = await mediator.Send(new ReplaceInvoiceCommand(
                id, request.ExternalDocumentRef, request.IssuedAt, request.DueAt,
                request.Items.Select(i => new InvoiceItemData(
                    i.SubscriptionId, i.ModuleId, i.CoverageStartAt, i.CoverageEndAt)).ToList(),
                tenantAccessor.Current.UserId ?? Guid.Empty, request.Reason), ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/billing-documents/{result.Value}", new { id = result.Value })
                : MapError(result.Error);
        }).RequireAuthorization();

        // GET /api/v1/companies/{id}/commercial-status — estado comercial de
        // solo lectura (Doc 08 §5.1, §7.3). RLS/EF garantiza 404 anti-enumeración
        // para el Company Administrator de otra empresa.
        app.MapGet("/api/v1/companies/{id:guid}/commercial-status", async (
            Guid id,
            IBillingDocumentsApi billingDocuments,
            ICompaniesApi companies,
            CancellationToken ct) =>
        {
            var company = await companies.GetByIdAsync(id, ct);
            if (company is null)
            {
                return Results.Problem(statusCode: 404, title: "not_found",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "Companies.NotFound"
                    });
            }

            var status = await billingDocuments.GetCommercialStatusAsync(id, ct);
            return Results.Ok(status);
        }).RequireAuthorization();

        return app;
    }

    /// <summary>Verifica rol de plataforma (CMP Admin Full, I-4).</summary>
    private static IResult? EnsurePlatformAdmin(ITenantContextAccessor tenantAccessor, string operation)
    {
        if (tenantAccessor.Current.IsPlatformAdmin)
        {
            return null;
        }

        return Results.Problem(statusCode: 403, title: "forbidden",
            detail: "La operación es exclusiva de CMP Admin (constitution §9.3, §9.4).");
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
}

/// <summary>Request de registro de factura externa (Doc 08 §7.3).</summary>
public sealed record RegisterInvoiceRequest(
    Guid CompanyId,
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    IReadOnlyList<InvoiceItemRequest> Items);

/// <summary>Ítem de cobertura del request de registro (constitution §9.1).</summary>
public sealed record InvoiceItemRequest(
    Guid SubscriptionId,
    Guid ModuleId,
    DateTimeOffset CoverageStartAt,
    DateTimeOffset CoverageEndAt);

/// <summary>Request de confirmación de pago (constitution §9.3).</summary>
public sealed record MarkInvoiceAsPaidRequest(DateTimeOffset PaidAt);

/// <summary>Request de anulación con motivo y confirmación administrativa especial
/// (obligatoria para facturas Paid, constitution §9.4).</summary>
public sealed record VoidInvoiceRequest(string Reason, bool SpecialAdministrativeConfirmation);

/// <summary>Request de factura de reemplazo (constitution §9.4).</summary>
public sealed record ReplaceInvoiceRequest(
    string ExternalDocumentRef,
    DateTimeOffset IssuedAt,
    DateTimeOffset DueAt,
    IReadOnlyList<InvoiceItemRequest> Items,
    string Reason);
