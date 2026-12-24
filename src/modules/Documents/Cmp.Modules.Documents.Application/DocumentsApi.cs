using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Documents.Domain;
using Cmp.Modules.Documents.PublicApi;

namespace Cmp.Modules.Documents.Application;

/// <summary>El objeto en el bucket no coincide con el SHA-256 de los metadatos
/// (corrupción/tampering): 409 integrity_violation + SecurityIncident (Doc 12 §4.1).</summary>
public sealed class DocumentIntegrityViolationException(string message) : InvalidOperationException(message);

/// <summary>
/// Implementación del contrato público (Doc 12 §5.1). Toda operación queda
/// auditada (constitution §13.3, §13.5) y ninguna dispara notificaciones
/// automáticas (constitution §13.5).
/// </summary>
public sealed class DocumentsApi(
    IDocumentMetadataRepository documents,
    ICompanyStorageQuotaRepository quotas,
    IDocumentStorage storage,
    IAuditRecorder audit,
    TimeProvider clock) : IDocumentsApi
{
    public async Task<DocumentMetadataDto?> GetMetadataAsync(Guid documentId, CancellationToken ct = default)
    {
        var document = await documents.FindByIdAsync(DocumentId.From(documentId), ct);
        return document is null ? null : Map(document);
    }

    /// <summary>
    /// W4-T7b: listado de metadatos de una empresa para la vista Documentos de la
    /// SPA (Doc 16 §4.3). La autorización de tenant la aplica el endpoint y RLS.
    /// </summary>
    public async Task<IReadOnlyList<DocumentMetadataDto>> ListCompanyDocumentsAsync(Guid companyId, CancellationToken ct = default)
    {
        var list = await documents.ListByCompanyAsync(companyId, ct);
        return list.Select(Map).ToList();
    }

    public async Task<bool> VerifyIntegrityAsync(Guid documentId, CancellationToken ct = default)
    {
        var document = await documents.FindByIdAsync(DocumentId.From(documentId), ct);
        if (document is null || document.Status == DocumentStatus.PhysicallyDeleted)
        {
            return false;
        }

        await using var stream = await storage.OpenReadStreamAsync(document.StorageKey, ct);
        var actualHash = await PdfValidationPipelineProxy.ComputeHashAsync(stream, ct);
        return string.Equals(actualHash, document.Sha256Hash, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<StorageQuotaUsageDto> GetQuotaUsageAsync(Guid companyId, CancellationToken ct = default)
    {
        var quota = await quotas.FindByCompanyIdAsync(companyId, ct)
            ?? CompanyStorageQuota.Create(companyId, CompanyStorageQuota.DefaultQuotaLimitBytes, clock.GetUtcNow());
        return new StorageQuotaUsageDto(quota.UsedBytes, quota.QuotaLimitBytes, quota.UsageRatio);
    }

    public async Task<bool> ArchiveAsync(Guid documentId, Guid actorId, CancellationToken ct = default)
    {
        var document = await documents.FindByIdAsync(DocumentId.From(documentId), ct);
        if (document is null)
        {
            return false;
        }

        document.Archive(clock.GetUtcNow());
        await documents.SaveChangesAsync(ct);
        await RecordAuditAsync(AuditEventCategory.Commercial, "documents.archive",
            document, actorId, beforeStatus: DocumentStatus.Active.ToString(), ct: ct);
        return true;
    }

    public async Task<bool> PhysicalDeleteAsync(
        Guid documentId, Guid actorId, string reason, bool stepUpVerified, CancellationToken ct = default)
    {
        var document = await documents.FindByIdAsync(DocumentId.From(documentId), ct);
        if (document is null)
        {
            return false;
        }

        var previousStatus = document.Status.ToString();
        // El agregado protege InvoiceOriginal y exige step-up (constitution §13.6).
        document.MarkPhysicallyDeleted(actorId, reason, stepUpVerified, clock.GetUtcNow());

        // Borrado del objeto en el bucket (solo tras aprobar el agregado).
        await storage.DeleteObjectAsync(document.StorageKey, ct);

        // Libera cuota (los InvoiceOriginal jamás llegan aquí, constitution §13.6).
        var quota = await quotas.FindByCompanyIdAsync(document.CompanyId, ct);
        if (quota is not null)
        {
            quota.ReleaseBytes(document.SizeBytes);
            await quotas.SaveChangesAsync(ct);
        }

        await documents.SaveChangesAsync(ct);
        await RecordAuditAsync(AuditEventCategory.Security, "documents.physical_delete",
            document, actorId, previousStatus, document.Status.ToString(), ct);
        return true;
    }

    /// <summary>
    /// Abre el stream del objeto y verifica su SHA-256 contra los metadatos
    /// (Doc 12 §4.1): el proxy nunca entrega un binario no verificado. Ante
    /// divergencia lanza <see cref="DocumentIntegrityViolationException"/> (→ 409).
    /// </summary>
    public async Task<Stream> OpenVerifiedStreamAsync(DocumentMetadata document, CancellationToken ct = default)
    {
        var stream = await storage.OpenReadStreamAsync(document.StorageKey, ct);
        try
        {
            // El stream de S3/MinIO (HashStream del SDK) no admite seek: se copia a
            // memoria (tamaño acotado por la validación de subida, Doc 12 §3) para
            // poder verificar el hash y luego entregar el binario desde el inicio.
            if (!stream.CanSeek)
            {
                var buffered = new MemoryStream(capacity: (int)Math.Min(document.SizeBytes, int.MaxValue));
                await stream.CopyToAsync(buffered, ct);
                await stream.DisposeAsync();
                buffered.Position = 0;
                stream = buffered;
            }

            var actualHash = await PdfValidationPipelineProxy.ComputeHashAsync(stream, ct);
            if (!string.Equals(actualHash, document.Sha256Hash, StringComparison.OrdinalIgnoreCase))
            {
                throw new DocumentIntegrityViolationException(
                    FormattableString.Invariant(
                        $"La integridad del documento {document.Id.Value} no pudo verificarse (Doc 12 §4.1)."));
            }

            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    /// <summary>Registro de auditoría (constitution §13.3): sin notificaciones (§13.5).</summary>
    private async Task RecordAuditAsync(
        AuditEventCategory category,
        string operation,
        DocumentMetadata document,
        Guid actorId,
        string? beforeStatus = null,
        string? afterStatus = null,
        CancellationToken ct = default)
    {
        JsonDocument? before = beforeStatus is null
            ? null
            : JsonSerializer.SerializeToDocument(new { status = beforeStatus });
        JsonDocument? after = afterStatus is null
            ? null
            : JsonSerializer.SerializeToDocument(new
            {
                status = afterStatus,
                sha256Hash = document.Sha256Hash,
            });

        await audit.RecordAsync(new AuditEntryDraft(
            category,
            AuditEventActorType.User,
            actorId,
            document.CompanyId,
            operation,
            "DocumentMetadata",
            document.Id.Value,
            before,
            after,
            new AuditEventOrigin(null, null, System.Environment.MachineName),
            null),
            ct);
    }

    private static DocumentMetadataDto Map(DocumentMetadata document) => new(
        document.Id.Value,
        document.CompanyId,
        document.StorageKey,
        document.FileName,
        document.FileExtension,
        document.MimeType,
        document.SizeBytes,
        document.Sha256Hash,
        document.Type.ToString(),
        document.Status.ToString(),
        document.UploadedByUserId,
        document.CreatedAt,
        document.ArchivedAt,
        document.PhysicallyDeletedAt);
}

/// <summary>
/// Indirección estática hacia el pipeline de validación (Infrastructure) sin acoplar
/// Application a la implementación: se resuelve por delegados inyectados al arrancar.
/// </summary>
public static class PdfValidationPipelineProxy
{
    /// <summary>Validación multicapa + hash en streaming (Doc 12 §3).</summary>
    public static Func<Stream, string, CancellationToken, Task<(string Sha256Hash, long SizeBytes)>> ValidateAsync { get; set; } =
        static async (stream, contentType, ct) =>
        {
            using var hasher = System.Security.Cryptography.IncrementalHash.CreateHash(
                System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                total += read;
                hasher.AppendData(buffer, 0, read);
            }

            return (Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant(), total);
        };

    /// <summary>Función de hash inyectada por Infrastructure al arrancar.</summary>
    public static Func<Stream, CancellationToken, Task<string>> ComputeHashAsync { get; set; } =
        static async (stream, ct) =>
        {
            using var hasher = System.Security.Cryptography.IncrementalHash.CreateHash(
                System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
            }

            return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        };
}
