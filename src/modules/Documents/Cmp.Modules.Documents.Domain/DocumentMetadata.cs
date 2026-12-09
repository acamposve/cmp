using System.Text.RegularExpressions;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Documents.Domain;

/// <summary>
/// Metadatos del documento (Doc 12 §2.1, constitution §13.1). El contenido binario
/// NUNCA reside en PostgreSQL (cero BYTEA): solo esta fila de metadatos con el hash
/// SHA-256 de integridad; el binario reside exclusivamente en Object Storage S3/MinIO.
/// </summary>
public sealed partial class DocumentMetadata : AggregateRoot<DocumentId>, ITenantEntity
{
    /// <summary>Límite estricto de tamaño (constitution §13.2): 10 MB.</summary>
    public const long MaxFileSizeBytes = 10_485_760;

    /// <summary>Extensión obligatoria (constitution §13.2: PDF exclusivo).</summary>
    public const string RequiredExtension = ".pdf";

    /// <summary>MIME obligatorio (constitution §13.2).</summary>
    public const string RequiredMimeType = "application/pdf";

    private DocumentMetadata() : base(default!) { } // EF

    private DocumentMetadata(DocumentId id) : base(id) { }

    /// <summary>Empresa propietaria: discriminador RLS (Doc 01 §5).</summary>
    public Guid CompanyId { get; set; }

    /// <summary>Clave determinista en Object Storage (Doc 12 §2.3).</summary>
    public string StorageKey { get; private set; } = string.Empty;

    /// <summary>Nombre original saneado (constitution §13.1).</summary>
    public string FileName { get; private set; } = string.Empty;

    /// <summary>Siempre ".pdf" (constitution §13.2).</summary>
    public string FileExtension { get; private set; } = RequiredExtension;

    /// <summary>Siempre "application/pdf" (constitution §13.2).</summary>
    public string MimeType { get; private set; } = RequiredMimeType;

    /// <summary>Tamaño exacto en bytes (≤ 10 MB, constitution §13.2).</summary>
    public long SizeBytes { get; private set; }

    /// <summary>Hash de integridad (hex 64 chars, constitution §13.1).</summary>
    public string Sha256Hash { get; private set; } = string.Empty;

    /// <summary>Tipo documental (constitution §13.6).</summary>
    public DocumentType Type { get; private set; }

    /// <summary>Estado del ciclo de vida (Doc 12 §2.1 regla 4).</summary>
    public DocumentStatus Status { get; private set; } = DocumentStatus.Active;

    /// <summary>Usuario que subió el documento (UUID v7, sin PII, constitution §14).</summary>
    public Guid UploadedByUserId { get; private set; }

    /// <summary>Creación del documento (UTC estricto, constitution §23.5).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Fecha del archivo lógico (UTC), si aplica.</summary>
    public DateTimeOffset? ArchivedAt { get; private set; }

    /// <summary>Fecha del borrado físico (UTC); los metadatos se retienen como lápida.</summary>
    public DateTimeOffset? PhysicallyDeletedAt { get; private set; }

    /// <summary>Actor que ejecutó el borrado físico (trazabilidad, Doc 12 §4.3).</summary>
    public Guid? PhysicallyDeletedBy { get; private set; }

    /// <inheritdoc />
    Guid ITenantEntity.CompanyId
    {
        get => CompanyId;
        set => CompanyId = value;
    }

    /// <summary>
    /// Fábrica única (Doc 12 §2.1): exige hash SHA-256 ya calculado por el pipeline
    /// de validación (Doc 12 §3). No existe forma de crear metadatos sin hash.
    /// </summary>
    public static DocumentMetadata Create(
        Guid companyId,
        string fileName,
        long sizeBytes,
        string sha256Hash,
        DocumentType type,
        Guid uploadedByUserId,
        DateTimeOffset nowUtc)
    {
        if (companyId == Guid.Empty)
        {
            throw new ArgumentException("El companyId es obligatorio.", nameof(companyId));
        }

        if (uploadedByUserId == Guid.Empty)
        {
            throw new ArgumentException("El uploadedByUserId es obligatorio.", nameof(uploadedByUserId));
        }

        var sanitizedFileName = SanitizeFileName(fileName);
        if (!sanitizedFileName.EndsWith(RequiredExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentValidationException(
                "Solo se aceptan documentos PDF (constitution §13.2).");
        }

        if (sizeBytes is <= 0 or > MaxFileSizeBytes)
        {
            throw new DocumentTooLargeException(sizeBytes);
        }

        if (!Sha256HashPattern().IsMatch(sha256Hash))
        {
            throw new DocumentValidationException(
                "El hash SHA-256 debe ser hexadecimal de 64 caracteres (constitution §13.1).");
        }

        var id = DocumentId.New();
        return new DocumentMetadata(DocumentId.From(id.Value))
        {
            CompanyId = companyId,
            StorageKey = BuildStorageKey(companyId, type, nowUtc, id.Value),
            FileName = sanitizedFileName,
            SizeBytes = sizeBytes,
            Sha256Hash = sha256Hash,
            Type = type,
            Status = DocumentStatus.Active,
            UploadedByUserId = uploadedByUserId,
            CreatedAt = nowUtc,
        };
    }

    /// <summary>
    /// Clave determinista de Object Storage aislada por tenant (Doc 12 §2.3):
    /// tenants/{companyId}/{documentType-kebab}/{yyyy}/{MM}/{documentId}.pdf.
    /// </summary>
    public static string BuildStorageKey(
        Guid companyId, DocumentType type, DateTimeOffset createdAtUtc, Guid documentId) =>
        FormattableString.Invariant(
            $"tenants/{companyId}/{ToKebabCase(type)}/{createdAtUtc.UtcDateTime:yyyy}/{createdAtUtc.UtcDateTime:MM}/{documentId}.pdf");

    /// <summary>
    /// Archivo lógico permanente (constitution §13.6): Active → LogicallyArchived.
    /// Reversible en la práctica operativa pero nunca elimina el objeto.
    /// </summary>
    public void Archive(DateTimeOffset nowUtc)
    {
        if (Status != DocumentStatus.Active)
        {
            throw new InvalidOperationException(
                $"Solo un documento Active puede archivarse (estado actual: {Status}).");
        }

        Status = DocumentStatus.LogicallyArchived;
        ArchivedAt = nowUtc;
    }

    /// <summary>
    /// Eliminación física autorizada (Doc 12 §4.3): exige step-up MFA verificado,
    /// motivo obligatorio y que el documento NO sea InvoiceOriginal (constitution
    /// §13.6: conservación permanente e inmutabilidad de facturas originales).
    /// </summary>
    public void MarkPhysicallyDeleted(Guid actorId, string reason, bool stepUpVerified, DateTimeOffset nowUtc)
    {
        if (Type == DocumentType.InvoiceOriginal)
        {
            // Conservación permanente (constitution §13.6, §19.5): prohibición absoluta.
            throw new ProtectedDocumentTypeException(
                "Las facturas originales tienen conservación permanente e inmutabilidad; " +
                "la eliminación física está prohibida (constitution §13.6, §19.5).");
        }

        if (!stepUpVerified)
        {
            throw new StepUpVerificationRequiredException(
                "La eliminación física exige step-up MFA verificado (Doc 12 §4.3).");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DocumentValidationException(
                "El motivo de la eliminación física es obligatorio (Doc 12 §4.3).");
        }

        if (Status == DocumentStatus.PhysicallyDeleted)
        {
            throw new InvalidOperationException("El documento ya fue eliminado físicamente.");
        }

        Status = DocumentStatus.PhysicallyDeleted;
        PhysicallyDeletedAt = nowUtc;
        PhysicallyDeletedBy = actorId;
    }

    /// <summary>Nombre original saneado: sin rutas ni caracteres de control (Doc 12 §2.1 regla 2).</summary>
    private static string SanitizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new DocumentValidationException("El nombre del archivo es obligatorio.");
        }

        // Path traversal: solo el nombre, sin directorios.
        var name = Path.GetFileName(fileName.Replace('\\', '/')).Trim();
        // Caracteres de control fuera.
        name = ControlChars().Replace(name, string.Empty);
        if (name.Length > 200)
        {
            name = name[..200];
        }

        if (name.Length == 0)
        {
            throw new DocumentValidationException("El nombre del archivo es obligatorio.");
        }

        return name;
    }

    private static string ToKebabCase(DocumentType type) => type switch
    {
        DocumentType.InvoiceOriginal => "invoice-original",
        DocumentType.IncidentEvidence => "incident-evidence",
        DocumentType.ConsentEvidence => "consent-evidence",
        _ => "general-commercial",
    };

    [GeneratedRegex(@"^[0-9a-f]{64}$", RegexOptions.IgnoreCase)]
    private static partial Regex Sha256HashPattern();

    [GeneratedRegex(@"[\x00-\x1F]")]
    private static partial Regex ControlChars();
}
