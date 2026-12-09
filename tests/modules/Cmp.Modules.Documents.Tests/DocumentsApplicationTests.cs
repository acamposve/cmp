using System.Security.Cryptography;
using System.Text;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Documents.Application;
using Cmp.Modules.Documents.Domain;
using Cmp.Modules.Documents.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Documents.Tests;

/// <summary>
/// Pruebas unitarias de Application (Doc 12 §5.1): ingesta con pipeline, proxy
/// autenticado con verificación SHA-256, cuotas y auditoría sin notificaciones
/// (constitution §13.3, §13.5).
/// </summary>
public class DocumentsApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly IDocumentMetadataRepository _documents = Substitute.For<IDocumentMetadataRepository>();
    private readonly ICompanyStorageQuotaRepository _quotas = Substitute.For<ICompanyStorageQuotaRepository>();
    private readonly IDocumentStorage _storage = Substitute.For<IDocumentStorage>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();

    /// <summary>Registro en memoria de cuotas materializadas por el upsert.</summary>
    private readonly Dictionary<Guid, CompanyStorageQuota> _quotasInMemory = new();

    public DocumentsApplicationTests()
    {
        _clock.GetUtcNow().Returns(Now);
        // El proxy usa el pipeline real de validación (los tests unitarios no
        // pasan por AddDocumentsModule, que es quien lo inyecta).
        PdfValidationPipelineProxy.ValidateAsync = async (stream, contentType, ct) =>
        {
            var result = await Cmp.Modules.Documents.Infrastructure.PdfValidationPipeline
                .ValidateAndHashAsync(stream, contentType, ct);
            return (result.Sha256Hash, result.SizeBytes);
        };
        // El upsert de cuota es idempotente: el sustituto materializa la fila y
        // FindByCompanyIdAsync la devuelve (simula el repositorio real).
        _quotas.EnsureQuotaRowAsync(Arg.Any<Guid>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var companyId = callInfo.Arg<Guid>();
                _quotasInMemory.TryAdd(companyId, CompanyStorageQuota.Create(
                    companyId, CompanyStorageQuota.DefaultQuotaLimitBytes, Now));
                return Task.CompletedTask;
            });
        _quotas.FindByCompanyIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => _quotasInMemory.GetValueOrDefault(callInfo.Arg<Guid>()));
    }

    private DocumentsApi CreateApi() => new(_documents, _quotas, _storage, _audit, _clock);

    private DocumentUploadService CreateUploadService() =>
        new(_documents, _quotas, _storage, _audit, _clock);

    private static byte[] BuildPdf(string? extraContent = null) =>
        System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n"
            + (extraContent ?? string.Empty)
            + "trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF");

    private static DocumentMetadata CreateDocument(DocumentType type = DocumentType.GeneralCommercial)
    {
        var pdf = System.Text.Encoding.Latin1.GetBytes("%PDF-1.4\ntrailer\nstartxref\n0\n%%EOF");
        var hash = Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant();
        return DocumentMetadata.Create(
            Guid.CreateVersion7(), "doc.pdf", pdf.Length, hash, type,
            Guid.CreateVersion7(), Now);
    }

    // ================================================================
    // Ingesta: pipeline + subida al bucket + metadatos + auditoría.
    // ================================================================
    [Fact]
    public async Task UploadPersistsMetadataAndObject()
    {
        var pdf = System.Text.Encoding.Latin1.GetBytes("%PDF-1.4\ntrailer\nstartxref\n0\n%%EOF");
        var companyId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        var result = await CreateUploadService().UploadAsync(new UploadDocumentRequest(
            companyId, "invoice.pdf", "application/pdf", new MemoryStream(pdf),
            DocumentType.InvoiceOriginal, userId), CancellationToken.None);

        result.SizeBytes.ShouldBe((long)pdf.Length);
        result.Sha256Hash.ShouldBe(Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant());
        result.StorageKey.ShouldStartWith($"tenants/{companyId}/");

        await _storage.Received(1).UploadAsync(
            result.StorageKey,
            Arg.Any<Stream>(),
            "application/pdf",
            Arg.Any<CancellationToken>());
        await _documents.Received(1).AddAsync(Arg.Any<DocumentMetadata>(), Arg.Any<CancellationToken>());
        await _documents.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _audit.Received(1).RecordAsync(Arg.Any<AuditEntryDraft>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadRejectsNonPdfExtensionBeforePipeline()
    {
        await Should.ThrowAsync<DocumentValidationException>(() =>
            CreateUploadService().UploadAsync(new UploadDocumentRequest(
                Guid.CreateVersion7(), "doc.docx", "application/pdf",
                new MemoryStream(new byte[] { 1 }), DocumentType.GeneralCommercial,
                Guid.CreateVersion7()), CancellationToken.None));

        await _storage.DidNotReceive().UploadAsync(
            Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadRejectsActiveContentWithoutPersisting()
    {
        var evil = System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n/JavaScript (evil)\ntrailer\nstartxref\n0\n%%EOF");
        await Should.ThrowAsync<ActiveContentForbiddenException>(() =>
            CreateUploadService().UploadAsync(new UploadDocumentRequest(
                Guid.CreateVersion7(), "evil.pdf", "application/pdf",
                new MemoryStream(evil), DocumentType.GeneralCommercial, Guid.CreateVersion7()),
                CancellationToken.None));

        await _storage.DidNotReceive().UploadAsync(
            Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _documents.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UploadReservesQuotaAndBlocksWhenExceeded()
    {
        var companyId = Guid.CreateVersion7();
        var quota = CompanyStorageQuota.Create(companyId, 100, Now);
        _quotas.FindByCompanyIdAsync(companyId, Arg.Any<CancellationToken>()).Returns(quota);
        var pdf = System.Text.Encoding.Latin1.GetBytes("%PDF-1.4\ntrailer\nstartxref\n0\n%%EOF");

        await CreateUploadService().UploadAsync(new UploadDocumentRequest(
            companyId, "small.pdf", "application/pdf", new MemoryStream(pdf),
            DocumentType.GeneralCommercial, Guid.CreateVersion7()), CancellationToken.None);
        quota.UsedBytes.ShouldBe((long)pdf.Length);

        // Siguiente ingesta (PDF válido de 200 bytes) excede la cuota → bloqueo.
        var bigPdf = System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n" + new string(' ', 130) + "trailer\nstartxref\n0\n%%EOF");
        await Should.ThrowAsync<StorageQuotaExceededException>(() =>
            CreateUploadService().UploadAsync(new UploadDocumentRequest(
                companyId, "big.pdf", "application/pdf",
                new MemoryStream(bigPdf), DocumentType.GeneralCommercial, Guid.CreateVersion7()),
                CancellationToken.None));
        quota.UsedBytes.ShouldBe((long)pdf.Length);
    }

    // ================================================================
    // Proxy autenticado: verificación SHA-256 al servir (Doc 12 §4.1).
    // ================================================================
    [Fact]
    public async Task OpenVerifiedStreamReturnsStreamWhenHashMatches()
    {
        var document = CreateDocument();
        var pdf = System.Text.Encoding.Latin1.GetBytes("%PDF-1.4\ntrailer\nstartxref\n0\n%%EOF");
        _storage.OpenReadStreamAsync(document.StorageKey, Arg.Any<CancellationToken>())
            .Returns(new MemoryStream(pdf));

        await using var stream = await CreateApi().OpenVerifiedStreamAsync(document);
        stream.CanRead.ShouldBeTrue();
    }

    [Fact]
    public async Task OpenVerifiedStreamThrowsOnCorruption()
    {
        var document = CreateDocument();
        // El objeto en el bucket fue alterado (corrupción/tampering, Doc 12 §4.1).
        _storage.OpenReadStreamAsync(document.StorageKey, Arg.Any<CancellationToken>())
            .Returns(new MemoryStream(new byte[] { 1, 2, 3, 4 }));

        await Should.ThrowAsync<DocumentIntegrityViolationException>(() =>
            CreateApi().OpenVerifiedStreamAsync(document));
    }

    [Fact]
    public async Task VerifyIntegrityReturnsFalseForMissingDocument()
    {
        (await CreateApi().VerifyIntegrityAsync(Guid.CreateVersion7())).ShouldBeFalse();
    }

    // ================================================================
    // Eliminación física: bloquea InvoiceOriginal y exige step-up (constitution §13.6).
    // ================================================================
    [Fact]
    public async Task PhysicalDeleteBlocksInvoiceOriginal()
    {
        var document = CreateDocument(DocumentType.InvoiceOriginal);
        _documents.FindByIdAsync(document.Id, Arg.Any<CancellationToken>()).Returns(document);

        await Should.ThrowAsync<ProtectedDocumentTypeException>(() =>
            CreateApi().PhysicalDeleteAsync(
                document.Id.Value, Guid.CreateVersion7(), "motivo", stepUpVerified: true));

        document.Status.ShouldBe(DocumentStatus.Active);
        await _storage.DidNotReceive().DeleteObjectAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PhysicalDeleteRequiresStepUp()
    {
        var document = CreateDocument(DocumentType.IncidentEvidence);
        _documents.FindByIdAsync(document.Id, Arg.Any<CancellationToken>()).Returns(document);

        await Should.ThrowAsync<StepUpVerificationRequiredException>(() =>
            CreateApi().PhysicalDeleteAsync(
                document.Id.Value, Guid.CreateVersion7(), "motivo", stepUpVerified: false));
    }

    [Fact]
    public async Task PhysicalDeleteRemovesObjectAndReleasesQuota()
    {
        var document = CreateDocument();
        var quota = CompanyStorageQuota.Create(document.CompanyId, 10_000, Now);
        quota.ReserveBytes(document.SizeBytes);
        _documents.FindByIdAsync(document.Id, Arg.Any<CancellationToken>()).Returns(document);
        _quotas.FindByCompanyIdAsync(document.CompanyId, Arg.Any<CancellationToken>()).Returns(quota);

        var deleted = await CreateApi().PhysicalDeleteAsync(
            document.Id.Value, Guid.CreateVersion7(), "autorización especial", stepUpVerified: true);

        deleted.ShouldBeTrue();
        document.Status.ShouldBe(DocumentStatus.PhysicallyDeleted);
        quota.UsedBytes.ShouldBe(0);
        await _storage.Received(1).DeleteObjectAsync(document.StorageKey, Arg.Any<CancellationToken>());
        await _audit.Received(1).RecordAsync(
            Arg.Is<AuditEntryDraft>(d => d.Category == AuditEventCategory.Security),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ArchiveMarksLogicallyArchivedAndAudits()
    {
        var document = CreateDocument();
        _documents.FindByIdAsync(document.Id, Arg.Any<CancellationToken>()).Returns(document);

        var archived = await CreateApi().ArchiveAsync(document.Id.Value, Guid.CreateVersion7());

        archived.ShouldBeTrue();
        document.Status.ShouldBe(DocumentStatus.LogicallyArchived);
        await _audit.Received(1).RecordAsync(
            Arg.Is<AuditEntryDraft>(d => d.Operation == "documents.archive"),
            Arg.Any<CancellationToken>());
    }

    // ================================================================
    // Sin notificaciones automáticas (constitution §13.5): las operaciones
    // documentales SOLO registran auditoría (ningún puerto de notificaciones
    // existe en el módulo; se verifica que la auditoría es el único efecto).
    // ================================================================
    [Fact]
    public async Task OperationsOnlyRecordAuditNeverNotify()
    {
        var document = CreateDocument();
        _documents.FindByIdAsync(document.Id, Arg.Any<CancellationToken>()).Returns(document);

        await CreateApi().ArchiveAsync(document.Id.Value, Guid.CreateVersion7());

        // La única interacción de salida además de persistencia es la auditoría.
        await _audit.Received(1).RecordAsync(Arg.Any<AuditEntryDraft>(), Arg.Any<CancellationToken>());
        await _storage.DidNotReceiveWithAnyArgs().UploadAsync(
            default!, default!, default!, default);
    }

    // ================================================================
    // Cuota: consumo expuesto para dashboard (Doc 12 §4.4).
    // ================================================================
    [Fact]
    public async Task GetQuotaUsageReturnsUsage()
    {
        var companyId = Guid.CreateVersion7();
        var quota = CompanyStorageQuota.Create(companyId, 1000, Now);
        quota.ReserveBytes(250);
        _quotas.FindByCompanyIdAsync(companyId, Arg.Any<CancellationToken>()).Returns(quota);

        var usage = await CreateApi().GetQuotaUsageAsync(companyId);

        usage.UsedBytes.ShouldBe(250);
        usage.QuotaBytes.ShouldBe(1000);
        usage.UsageRatio.ShouldBe(0.25);
    }

    private static readonly byte[] PdfBytes = System.Text.Encoding.Latin1.GetBytes(
        "%PDF-1.4\ntrailer\nstartxref\n0\n%%EOF");
}
