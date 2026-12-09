using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Documents.Domain;

namespace Cmp.Modules.Documents.Application;

/// <summary>
/// Ingesta de documentos (Doc 12 §3, §5.2): el pipeline de validación es la única
/// puerta de entrada de binarios. El objeto solo se persiste en Object Storage y
/// los metadatos en PostgreSQL si el pipeline completo aprueba. Registra auditoría
/// y reserva cuota; sin notificaciones automáticas (constitution §13.5).
/// </summary>
public sealed class DocumentUploadService(
    IDocumentMetadataRepository documents,
    ICompanyStorageQuotaRepository quotas,
    IDocumentStorage storage,
    IAuditRecorder audit,
    TimeProvider clock)
{
    /// <summary>
    /// Ingesta end-to-end (Doc 12 §3.1): valida el PDF multicapa, sube el objeto al
    /// bucket con hash en streaming y persiste los metadatos. Ante cualquier fallo
    /// no se persiste nada (ni bucket ni metadatos, Doc 12 §3.1 regla 2).
    /// </summary>
    public async Task<UploadDocumentResult> UploadAsync(UploadDocumentRequest request, CancellationToken ct = default)
    {
        // Capa 1: extensión (constitution §13.2: PDF exclusivo).
        if (!request.FileName.EndsWith(DocumentMetadata.RequiredExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentValidationException(
                "Solo se aceptan documentos con extensión .pdf (constitution §13.2).");
        }

        // Cuota ANTES de subir: al alcanzar el límite la ingesta se bloquea (Doc 12 §4.4).
        // Upsert atómico idempotente (INSERT ... ON CONFLICT DO NOTHING, Doc 12 §4.4):
        // dos ingestas concurrentes de la misma empresa nunca duplican la fila.
        await quotas.EnsureQuotaRowAsync(
            request.CompanyId, CompanyStorageQuota.DefaultQuotaLimitBytes, ct);
        var quota = await quotas.FindByCompanyIdAsync(request.CompanyId, ct)
            ?? throw new InvalidOperationException("No se pudo inicializar la cuota de almacenamiento.");

        // Pipeline de validación multicapa + hash en streaming (Doc 12 §3).
        var validation = await PdfValidationPipelineProxy.ValidateAsync(
            request.Content, request.DeclaredContentType, ct);

        // El tamaño real del stream manda (un Content-Length mentiroso no elude el corte).
        var document = DocumentMetadata.Create(
            request.CompanyId,
            request.FileName,
            validation.SizeBytes,
            validation.Sha256Hash,
            request.Type,
            request.UploadedByUserId,
            clock.GetUtcNow());

        quota.ReserveBytes(validation.SizeBytes);

        // Subida al bucket con la clave determinista (Doc 12 §2.3).
        request.Content.Position = 0;
        await storage.UploadAsync(document.StorageKey, request.Content, DocumentMetadata.RequiredMimeType, ct);

        await documents.AddAsync(document, ct);
        await documents.SaveChangesAsync(ct);
        await quotas.SaveChangesAsync(ct);

        await audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Commercial,
            AuditEventActorType.User,
            request.UploadedByUserId,
            request.CompanyId,
            "documents.upload",
            "DocumentMetadata",
            document.Id.Value,
            null,
            System.Text.Json.JsonSerializer.SerializeToDocument(new
            {
                sha256Hash = document.Sha256Hash,
                document.SizeBytes,
                type = document.Type.ToString(),
            }),
            new AuditEventOrigin(null, null, System.Environment.MachineName),
            null),
            ct);

        return new UploadDocumentResult(
            document.Id.Value, document.StorageKey, document.Sha256Hash, document.SizeBytes);
    }
}
