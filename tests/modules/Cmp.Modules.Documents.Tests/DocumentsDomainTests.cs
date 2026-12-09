using System.Security.Cryptography;
using System.Text;
using Cmp.Modules.Documents.Domain;
using Cmp.Modules.Documents.Infrastructure;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Documents.Tests;

/// <summary>
/// Pruebas unitarias U1–U13 (Doc 12 §5.3): límites de tamaño, validación multicapa
/// del PDF, SHA-256 en streaming, StorageKey determinista e inmutabilidad de
/// InvoiceOriginal (constitution §13.2, §13.6).
/// </summary>
public class DocumentsDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    /// <summary>PDF mínimo válido: firma mágica + trailer + %%EOF.</summary>
    private static byte[] BuildPdf(string? extraContent = null, int padBytes = 0) =>
        System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n"
            + (extraContent ?? string.Empty)
            + new string(' ', Math.Max(0, padBytes))
            + "trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF");

    // ================================================================
    // U1: límite de tamaño — 10.485.761 bytes → rechazo; nada persistido.
    // ================================================================
    [Fact]
    public async Task U1FileSizeLimitExceededIsRejected()
    {
        var oversized = BuildPdf(padBytes: (int)DocumentMetadata.MaxFileSizeBytes);
        await Should.ThrowAsync<DocumentTooLargeException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(oversized), "application/pdf"));
    }

    // ================================================================
    // U2: exactamente 10.485.760 bytes → aceptado.
    // ================================================================
    [Fact]
    public async Task U2ExactSizeLimitIsAccepted()
    {
        // Header (45) + pad + trailer (43) = 88 bytes fijos.
        var content = BuildPdf(padBytes: (int)DocumentMetadata.MaxFileSizeBytes - 88);
        var result = await PdfValidationPipeline.ValidateAndHashAsync(
            new MemoryStream(content), "application/pdf");
        result.SizeBytes.ShouldBe(DocumentMetadata.MaxFileSizeBytes);
    }

    // ================================================================
    // U3: extensión incorrecta → rechazo (constitution §13.2).
    // ================================================================
    [Fact]
    public void U3WrongExtensionIsRejected()
    {
        Should.Throw<DocumentValidationException>(() => DocumentMetadata.Create(
            Guid.CreateVersion7(), "invoice.docx", 100,
            new string('a', 64), DocumentType.GeneralCommercial, Guid.CreateVersion7(), Now));
    }

    // ================================================================
    // U4: MIME incorrecto → rechazo (Doc 12 §3.3 capa 2).
    // ================================================================
    [Fact]
    public async Task U4WrongMimeTypeIsRejected()
    {
        await Should.ThrowAsync<DocumentValidationException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(BuildPdf()), "application/msword"));
    }

    // ================================================================
    // U5/U6: firma mágica — %PDF- pasa; archivo renombrado → rechazo.
    // ================================================================
    [Fact]
    public async Task U5MagicBytesAreValidated()
    {
        // Un ZIP renombrado a .pdf se rechaza por firma mágica (capa 3).
        var fake = System.Text.Encoding.Latin1.GetBytes("PK\x03\x04 fake zip content");
        await Should.ThrowAsync<DocumentValidationException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(fake), "application/pdf"));

        // Un PDF real pasa.
        var result = await PdfValidationPipeline.ValidateAndHashAsync(
            new MemoryStream(BuildPdf()), "application/pdf");
        result.Sha256Hash.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task U6RenamedExeIsRejectedByMagicBytes()
    {
        var exe = System.Text.Encoding.Latin1.GetBytes("MZ\x90\x00 fake executable content");
        var ex = await Should.ThrowAsync<DocumentValidationException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(exe), "application/pdf"));
        ex.Message.ShouldContain("%PDF-");
    }

    // ================================================================
    // U7: PDF corrupto/truncado (sin %%EOF o sin startxref) → rechazo.
    // ================================================================
    [Fact]
    public async Task U7TruncatedPdfIsRejected()
    {
        var truncated = System.Text.Encoding.Latin1.GetBytes("%PDF-1.4 incomplete no eof");
        await Should.ThrowAsync<DocumentValidationException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(truncated), "application/pdf"));
    }

    // ================================================================
    // U8: PDF encriptado (/Encrypt) → rechazo (Doc 12 §3.3 capa 5).
    // ================================================================
    [Fact]
    public async Task U8EncryptedPdfIsRejected()
    {
        var encrypted = System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n1 0 obj\n<< /Encrypt >>\nendobj\ntrailer\nstartxref\n0\n%%EOF");
        await Should.ThrowAsync<DocumentValidationException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(encrypted), "application/pdf"));
    }

    // ================================================================
    // U9: contenido activo prohibido → rechazo (constitution §13.2).
    // ================================================================
    [Theory]
    [InlineData("/JS")]
    [InlineData("/JavaScript")]
    [InlineData("/OpenAction")]
    [InlineData("/Launch")]
    [InlineData("/AA")]
    [InlineData("/EmbeddedFile")]
    public async Task U9ActiveContentIsRejected(string marker)
    {
        var pdf = System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n" + marker + " (evil)\ntrailer\nstartxref\n0\n%%EOF");
        await Should.ThrowAsync<ActiveContentForbiddenException>(() =>
            PdfValidationPipeline.ValidateAndHashAsync(
                new MemoryStream(pdf), "application/pdf"));
    }

    // ================================================================
    // U10: SHA-256 en streaming == hash de referencia del archivo completo.
    // ================================================================
    [Fact]
    public async Task U10StreamingHashMatchesReference()
    {
        var pdf = BuildPdf();
        var result = await PdfValidationPipeline.ValidateAndHashAsync(
            new MemoryStream(pdf), "application/pdf");
        var expected = Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant();
        result.Sha256Hash.ShouldBe(expected);
        result.SizeBytes.ShouldBe((long)pdf.Length);
    }

    // ================================================================
    // U11: StorageKey determinista con prefijo tenants/{companyId}/ (Doc 12 §2.3).
    // ================================================================
    [Fact]
    public void U11StorageKeyIsDeterministicAndTenantIsolated()
    {
        var companyId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();
        var first = DocumentMetadata.BuildStorageKey(
            companyId, DocumentType.InvoiceOriginal, Now, documentId);
        var second = DocumentMetadata.BuildStorageKey(
            companyId, DocumentType.InvoiceOriginal, Now, documentId);

        first.ShouldBe(second);
        first.ShouldStartWith($"tenants/{companyId}/invoice-original/");
        first.ShouldEndWith($"{documentId}.pdf");

        // Otra empresa → otra clave (aislamiento por tenant en la clave, Doc 12 §2.3).
        var other = DocumentMetadata.BuildStorageKey(
            Guid.CreateVersion7(), DocumentType.InvoiceOriginal, Now, documentId);
        other.ShouldNotBe(first);
    }

    // ================================================================
    // U12: inmutabilidad de InvoiceOriginal — sin eliminación física (constitution §13.6).
    // ================================================================
    [Fact]
    public void U12InvoiceOriginalCannotBePhysicallyDeleted()
    {
        var document = CreateDocument(DocumentType.InvoiceOriginal);

        Should.Throw<ProtectedDocumentTypeException>(() =>
            document.MarkPhysicallyDeleted(Guid.CreateVersion7(), "motivo", stepUpVerified: true, Now));
        document.Status.ShouldBe(DocumentStatus.Active);
    }

    // ================================================================
    // U13: transiciones de estado válidas (Doc 12 §5.3 U13).
    // ================================================================
    [Fact]
    public void U13ValidStateTransitions()
    {
        var document = CreateDocument(DocumentType.GeneralCommercial);
        document.Status.ShouldBe(DocumentStatus.Active);

        document.Archive(Now);
        document.Status.ShouldBe(DocumentStatus.LogicallyArchived);

        Should.Throw<InvalidOperationException>(() => document.Archive(Now));
    }

    // ================================================================
    // U-extra: step-up MFA obligatorio y motivo obligatorio (Doc 12 §4.3).
    // ================================================================
    [Fact]
    public void PhysicalDeleteRequiresStepUpAndReason()
    {
        var document = CreateDocument(DocumentType.IncidentEvidence);

        Should.Throw<StepUpVerificationRequiredException>(() =>
            document.MarkPhysicallyDeleted(Guid.CreateVersion7(), "motivo", stepUpVerified: false, Now));
        Should.Throw<DocumentValidationException>(() =>
            document.MarkPhysicallyDeleted(Guid.CreateVersion7(), " ", stepUpVerified: true, Now));
    }

    [Fact]
    public void PhysicalDeleteMarksTombstone()
    {
        var document = CreateDocument(DocumentType.IncidentEvidence);
        var actorId = Guid.CreateVersion7();

        document.MarkPhysicallyDeleted(actorId, "autorización especial", stepUpVerified: true, Now);

        document.Status.ShouldBe(DocumentStatus.PhysicallyDeleted);
        document.PhysicallyDeletedAt.ShouldBe(Now);
        document.PhysicallyDeletedBy.ShouldBe(actorId);
    }

    // ================================================================
    // U-extra: cuotas 80 % / 95 % (Doc 12 §4.4, constitution §19.5).
    // ================================================================
    [Fact]
    public void QuotaThresholdsEvaluateCorrectly()
    {
        var quota = CompanyStorageQuota.Create(Guid.CreateVersion7(), 1000, Now);
        quota.EvaluateThreshold().ShouldBe(QuotaAlertThreshold.None);

        quota.ReserveBytes(800); // 80 % exacto
        quota.EvaluateThreshold().ShouldBe(QuotaAlertThreshold.Pct80);

        quota.ReserveBytes(150); // 95 % exacto
        quota.EvaluateThreshold().ShouldBe(QuotaAlertThreshold.Pct95);
    }

    [Fact]
    public void QuotaExceededBlocksIngestionWithoutDeletingAnything()
    {
        var quota = CompanyStorageQuota.Create(Guid.CreateVersion7(), 100, Now);
        quota.ReserveBytes(90);

        Should.Throw<StorageQuotaExceededException>(() => quota.ReserveBytes(20));
        quota.UsedBytes.ShouldBe(90); // nada se borra (constitution §13.6)
    }

    [Fact]
    public void QuotaReleaseBytesReducesUsage()
    {
        var quota = CompanyStorageQuota.Create(Guid.CreateVersion7(), 1000, Now);
        quota.ReserveBytes(500);
        quota.ReleaseBytes(400);
        quota.UsedBytes.ShouldBe(100);
        quota.EvaluateThreshold().ShouldBe(QuotaAlertThreshold.None);
    }

    [Fact]
    public void QuotaRehydrateRestoresState()
    {
        var companyId = Guid.CreateVersion7();
        var quota = CompanyStorageQuota.Rehydrate(
            companyId, 2000, 1900, QuotaAlertThreshold.Pct95);

        quota.CompanyId.ShouldBe(companyId);
        quota.QuotaLimitBytes.ShouldBe(2000);
        quota.UsedBytes.ShouldBe(1900);
        quota.LastAlertThreshold.ShouldBe(QuotaAlertThreshold.Pct95);
        quota.UsageRatio.ShouldBe(0.95);
    }

    [Fact]
    public void QuotaRecomputeAlertThresholdUpdatesState()
    {
        var quota = CompanyStorageQuota.Create(Guid.CreateVersion7(), 1000, Now);
        quota.LastAlertThreshold.ShouldBe(QuotaAlertThreshold.None);

        quota.ReserveBytes(960); // 96 %
        quota.RecomputeAlertThreshold();
        quota.LastAlertThreshold.ShouldBe(QuotaAlertThreshold.Pct95);
    }

    [Fact]
    public void QuotaCreateRejectsInvalidInput()
    {
        Should.Throw<ArgumentException>(() =>
            CompanyStorageQuota.Create(Guid.Empty, 1000, Now));
        Should.Throw<ArgumentException>(() => CompanyStorageQuota.Create(
            Guid.CreateVersion7(), 0, Now));
        Should.Throw<ArgumentException>(() =>
            CompanyStorageQuota.Create(Guid.CreateVersion7(), 1000, Now).ReserveBytes(0));
    }

    // ================================================================
    // U-extra: sanitización del nombre (path traversal) y validaciones de fábrica.
    // ================================================================
    [Fact]
    public void FileNameSanitizationBlocksPathTraversal()
    {
        var document = DocumentMetadata.Create(
            Guid.CreateVersion7(), "../../etc/passwd.pdf", 100,
            new string('a', 64), DocumentType.GeneralCommercial, Guid.CreateVersion7(), Now);
        document.FileName.ShouldBe("passwd.pdf");
        document.StorageKey.ShouldNotContain("..");
    }

    [Fact]
    public void CreateRejectsInvalidHashAndSize()
    {
        Should.Throw<DocumentValidationException>(() => DocumentMetadata.Create(
            Guid.CreateVersion7(), "doc.pdf", 100, "no-hash", DocumentType.GeneralCommercial,
            Guid.CreateVersion7(), Now));
        Should.Throw<DocumentTooLargeException>(() => DocumentMetadata.Create(
            Guid.CreateVersion7(), "big.pdf", DocumentMetadata.MaxFileSizeBytes + 1,
            new string('a', 64), DocumentType.GeneralCommercial, Guid.CreateVersion7(), Now));
        Should.Throw<ArgumentException>(() => DocumentMetadata.Create(
            Guid.Empty, "ok.pdf", 100, new string('a', 64), DocumentType.GeneralCommercial,
            Guid.CreateVersion7(), Now));
    }

    private static DocumentMetadata CreateDocument(DocumentType type) =>
        DocumentMetadata.Create(
            Guid.CreateVersion7(), "test.pdf", 100, new string('a', 64),
            type, Guid.CreateVersion7(), Now);
}
