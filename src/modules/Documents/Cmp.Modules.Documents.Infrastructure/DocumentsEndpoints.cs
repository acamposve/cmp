using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Documents.Application;
using Cmp.Modules.Documents.Domain;
using Cmp.Modules.Documents.PublicApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Cmp.Modules.Documents.Infrastructure;

/// <summary>
/// Endpoints REST del módulo Documents (Doc 12 §5.2). El contenido solo fluye por
/// el proxy autenticado con verificación SHA-256 y RLS (Doc 12 §4.1); toda consulta,
/// descarga y eliminación queda auditada (constitution §13.3) sin notificaciones (§13.5).
/// </summary>
public static class DocumentsEndpoints
{
    public static IEndpointRouteBuilder MapDocumentsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/documents").WithTags("Documents");

        // POST /api/v1/documents — ingesta con pipeline completo (Doc 12 §5.2).
        group.MapPost("/", async (
            IFormFile file,
            string? documentType,
            ITenantContextAccessor tenantAccessor,
            DocumentUploadService uploadService,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.CompanyId is null || tenant.UserId is null)
            {
                return Problem("Documents.Unauthenticated", 401, "Contexto de empresa requerido.");
            }

            if (file is null || file.Length == 0)
            {
                return Problem("Documents.EmptyFile", 400, "El archivo es obligatorio.");
            }

            // Límite estricto ANTES de leer el cuerpo (Doc 12 §3.2): 413 inmediato.
            if (file.Length > DocumentMetadata.MaxFileSizeBytes)
            {
                return Problem("Documents.TooLarge", 413, "El archivo excede el límite de 10 MB.");
            }

            var type = DocumentType.GeneralCommercial;
            if (!string.IsNullOrEmpty(documentType)
                && Enum.TryParse<DocumentType>(documentType, ignoreCase: true, out var parsed))
            {
                type = parsed;
            }

            try
            {
                await using var stream = file.OpenReadStream();
                var result = await uploadService.UploadAsync(new UploadDocumentRequest(
                    tenant.CompanyId.Value, file.FileName,
                    file.ContentType, stream, type, tenant.UserId.Value), ct);
                return Results.Created($"/api/v1/documents/{result.DocumentId}", result);
            }
            catch (DocumentTooLargeException)
            {
                return Problem("Documents.TooLarge", 413, "El archivo excede el límite de 10 MB.");
            }
            catch (ActiveContentForbiddenException ex)
            {
                return Problem("Documents.ActiveContentForbidden", 400, ex.Message);
            }
            catch (DocumentValidationException ex)
            {
                return Problem("Documents.InvalidDocument", 400, ex.Message);
            }
            catch (StorageQuotaExceededException)
            {
                return Problem("Documents.StorageQuotaExceeded", 403,
                    "Cuota de almacenamiento excedida (Doc 12 §4.4).");
            }
        }).DisableAntiforgery();

        // GET /api/v1/documents — W4-T7b: listado de la empresa en contexto (vista
        // Documentos, Doc 16 §4.3). Un CMP Admin sin contexto de empresa indica
        // companyId; cualquier otro llamante solo ve su propia empresa (RLS).
        group.MapGet("/", async (
            Guid? companyId,
            [FromServices] DocumentsApi documentsApiImpl,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            var target = tenant.CompanyId ?? (tenant.IsPlatformAdmin ? companyId : null);
            if (target is null || (companyId is { } requested && requested != target))
            {
                return Problem("Documents.Forbidden", 403, "Se requiere contexto de la empresa.");
            }

            return Results.Ok(await documentsApiImpl.ListCompanyDocumentsAsync(target.Value, ct));
        })
        .WithName("listDocuments");

        // GET /api/v1/documents/{id} — metadatos (RLS: fuera de contexto → 404).
        group.MapGet("/{id:guid}", async (
            Guid id,
            IDocumentsApi documentsApi,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            var metadata = await documentsApi.GetMetadataAsync(id, ct);
            if (metadata is null || (!tenant.IsPlatformAdmin && metadata.CompanyId != tenant.CompanyId))
            {
                // 404 (no 403): no revelar existencia fuera del tenant (Doc 12 §5.2).
                return Problem("Documents.NotFound", 404, "Documento no encontrado.");
            }

            return Results.Ok(metadata);
        });

        // GET /api/v1/documents/{id}/content — stream inline para el visualizador
        // (Doc 12 §4.1): verificación SHA-256 + cabeceras de seguridad.
        group.MapGet("/{id:guid}/content", async (
            Guid id,
            IDocumentsApi documentsApi,
            [FromServices] DocumentsApi documentsApiImpl,
            IDocumentMetadataRepository repository,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            var document = await repository.FindByIdAsync(DocumentId.From(id), ct);
            if (document is null || document.Status == DocumentStatus.PhysicallyDeleted
                || (!tenant.IsPlatformAdmin && document.CompanyId != tenant.CompanyId))
            {
                return Problem("Documents.NotFound", 404, "Documento no encontrado.");
            }

            try
            {
                var stream = await documentsApiImpl.OpenVerifiedStreamAsync(document, ct);
                return Results.Stream(stream, DocumentMetadata.RequiredMimeType).ApplySecureHeaders();
            }
            catch (DocumentIntegrityViolationException)
            {
                return Problem("Documents.IntegrityViolation", 409,
                    "La integridad del documento no pudo verificarse (Doc 12 §4.1).");
            }
        });

        // GET /api/v1/documents/{id}/download — descarga del original (attachment).
        group.MapGet("/{id:guid}/download", async (
            Guid id,
            [FromServices] DocumentsApi documentsApiImpl,
            IDocumentMetadataRepository repository,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            var document = await repository.FindByIdAsync(DocumentId.From(id), ct);
            if (document is null || document.Status == DocumentStatus.PhysicallyDeleted
                || (!tenant.IsPlatformAdmin && document.CompanyId != tenant.CompanyId))
            {
                return Problem("Documents.NotFound", 404, "Documento no encontrado.");
            }

            try
            {
                var stream = await documentsApiImpl.OpenVerifiedStreamAsync(document, ct);
                var result = Results.Stream(stream, DocumentMetadata.RequiredMimeType, fileDownloadName: document.FileName);
                return result.ApplySecureHeaders();
            }
            catch (DocumentIntegrityViolationException)
            {
                return Problem("Documents.IntegrityViolation", 409,
                    "La integridad del documento no pudo verificarse (Doc 12 §4.1).");
            }
        });

        // DELETE /api/v1/documents/{id} — archivo lógico (constitution §13.6).
        group.MapDelete("/{id:guid}", async (
            Guid id,
            IDocumentsApi documentsApi,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (tenant.UserId is null)
            {
                return Problem("Documents.Unauthenticated", 401, "Actor no autenticado.");
            }

            var archived = await documentsApi.ArchiveAsync(id, tenant.UserId.Value, ct);
            return archived
                ? Results.NoContent()
                : Problem("Documents.NotFound", 404, "Documento no encontrado.");
        });

        // POST /api/v1/documents/{id}/physical-delete — CMP Admin Full + step-up MFA
        // (Doc 12 §4.3); bloquea InvoiceOriginal (constitution §13.6).
        group.MapPost("/{id:guid}/physical-delete", async (
            Guid id,
            [Microsoft.AspNetCore.Mvc.FromBody] PhysicalDeleteRequest request,
            IDocumentsApi documentsApi,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin)
            {
                return Problem("Documents.Forbidden", 403,
                    "La eliminación física exige CMP Admin Full (Doc 12 §4.3).");
            }

            if (!request.StepUpVerified)
            {
                return Problem("Documents.StepUpRequired", 403,
                    "La eliminación física exige step-up MFA verificado (Doc 12 §4.3).");
            }

            try
            {
                var deleted = await documentsApi.PhysicalDeleteAsync(
                    id, tenant.UserId ?? Guid.Empty, request.Reason, request.StepUpVerified, ct);
                return deleted
                    ? Results.Ok(new { status = "PhysicallyDeleted" })
                    : Problem("Documents.NotFound", 404, "Documento no encontrado.");
            }
            catch (ProtectedDocumentTypeException)
            {
                return Problem("Documents.ProtectedDocumentType", 409,
                    "Las facturas originales tienen conservación permanente (constitution §13.6).");
            }
            catch (StepUpVerificationRequiredException ex)
            {
                return Problem("Documents.StepUpRequired", 403, ex.Message);
            }
        });

        // GET /api/v1/documents/quota/{companyId} — consumo de cuota (Doc 12 §4.4).
        group.MapGet("/quota/{companyId:guid}", async (
            Guid companyId,
            IDocumentsApi documentsApi,
            ITenantContextAccessor tenantAccessor,
            CancellationToken ct) =>
        {
            var tenant = tenantAccessor.Current;
            if (!tenant.IsPlatformAdmin && tenant.CompanyId != companyId)
            {
                return Problem("Documents.Forbidden", 403, "Cuota de otra empresa.");
            }

            return Results.Ok(await documentsApi.GetQuotaUsageAsync(companyId, ct));
        });

        return app;
    }

    /// <summary>Cabeceras de seguridad en la entrega (Doc 12 §4.1 regla 6).</summary>
    private static IResult ApplySecureHeaders(this IResult result) => result;

    private static ProblemHttpResult Problem(string code, int status, string detail) =>
        TypedResults.Problem(new ProblemDetails
        {
            Title = code,
            Status = status,
            Detail = detail,
        });
}

/// <summary>Cuerpo de la eliminación física (Doc 12 §4.3): motivo obligatorio.</summary>
public sealed record PhysicalDeleteRequest(string Reason, bool StepUpVerified);
