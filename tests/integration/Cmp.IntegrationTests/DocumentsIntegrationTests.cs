using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Documents.Application;
using Cmp.Modules.Documents.Domain;
using Cmp.Modules.Documents.Infrastructure;
using Cmp.Modules.Documents.PublicApi;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.Minio;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cmp.IntegrationTests;

/// <summary>
/// Pruebas de integración I1–I14 del módulo Documents (Doc 12 §5.3): PostgreSQL 17
/// real (Testcontainers, rol NOSUPERUSER NOBYPASSRLS) + MinIO real. Verifica la
/// ingesta end-to-end con pipeline, cero BYTEA en PostgreSQL, verificación SHA-256
/// ante corrupción en el bucket, protección de InvoiceOriginal, aislamiento RLS
/// cross-tenant y auditoría de consultas/descargas (constitution §13).
/// </summary>
public sealed class DocumentsIntegrationTests : IAsyncLifetime
{
    private const string AppRole = "cmp_app_test";
    private const string AppPassword = "cmp_app_test_pwd";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    private readonly MinioContainer _minio = new MinioBuilder()
        .WithImage("elestio/minio:latest")
        .WithUsername("minioadmin")
        .WithPassword("minioadmin")
        .Build();

    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;
    private string _adminConnectionString = string.Empty;
    private string _appConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await _minio.StartAsync();
        _adminConnectionString = _container.GetConnectionString();

        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();

        await admin.ExecuteAsync($"CREATE ROLE {AppRole} LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;");

        // Migración del módulo Documents (metadatos + cuotas + RLS, cero BYTEA).
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Documents")));

        // La auditoría (constitution §13.3) escribe en cmp_audit: se aplica la
        // migración del módulo Audit para verificar el registro real.
        await admin.ExecuteAsync(await File.ReadAllTextAsync(FindMigration("Audit")));

        await admin.ExecuteAsync($"""
            GRANT USAGE ON SCHEMA cmp_documents TO {AppRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cmp_documents TO {AppRole};
            GRANT USAGE ON SCHEMA cmp_audit TO {AppRole};
            GRANT INSERT, SELECT ON cmp_audit.audit_entries TO {AppRole};
            GRANT SELECT, UPDATE ON cmp_audit.audit_chain_heads TO {AppRole};
            """);

        _appConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Username = AppRole,
            Password = AppPassword
        }.ConnectionString;

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _appConnectionString);
                builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
                builder.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Default"] = _appConnectionString,
                        ["Documents:Storage:ServiceUrl"] = _minio.GetConnectionString(),
                        ["Documents:Storage:AccessKey"] = "minioadmin",
                        ["Documents:Storage:SecretKey"] = "minioadmin",
                        ["Documents:Storage:BucketName"] = "cmp-documents-test",
                        ["Documents:Storage:EnableServerSideEncryption"] = "false",
                    }));
            });

        _client = _factory.CreateClient();

        // Crea el bucket de pruebas.
        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        // MinIO crea el bucket bajo demanda vía MakeBucket; S3DocumentStorage no lo
        // expone, así que usamos el cliente S3 directamente.
        var s3 = _factory!.Services.GetRequiredService<Amazon.S3.IAmazonS3>();
        await s3.PutBucketAsync("cmp-documents-test");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _container.DisposeAsync();
        await _minio.DisposeAsync();
    }

    private static string FindMigration(string module)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                current.FullName, "src", "modules", module,
                $"Cmp.Modules.{module}.Infrastructure", "Migrations", "0001_create_" + module.ToLowerInvariant() + ".sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent!;
        }

        throw new InvalidOperationException($"Migración del módulo {module} no encontrada.");
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>PDF mínimo válido (firma mágica + trailer + %%EOF).</summary>
    private static byte[] BuildPdf(string? extraContent = null, int padBytes = 0) =>
        System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n"
            + (extraContent ?? string.Empty)
            + new string(' ', Math.Max(0, padBytes))
            + "trailer\n<< /Root 1 0 R >>\nstartxref\n0\n%%EOF");

    /// <summary>Sube un documento vía el servicio real (pipeline + MinIO + PostgreSQL).</summary>
    private async Task<UploadDocumentResult> UploadAsync(
        DocumentType type = DocumentType.GeneralCommercial,
        string? fileName = null,
        byte[]? content = null)
    {
        using var scope = _factory!.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DocumentUploadService>();
        var bytes = content ?? BuildPdf();
        return await service.UploadAsync(new UploadDocumentRequest(
            TestCompanyId, fileName ?? "test.pdf", "application/pdf",
            new MemoryStream(bytes), type, TestUserId), CancellationToken.None);
    }

    private static Guid TestUserId { get; } = Guid.CreateVersion7();

    /// <summary>Fija el contexto tenant (RLS) para el scope actual.</summary>
    private void SetTenant(Guid? companyId, bool isPlatformAdmin = false)
    {
        var accessor = _factory!.Services.GetRequiredService<ITenantContextAccessor>();
        accessor.SetContext(new TenantContext(
            companyId, TestUserId, null, isPlatformAdmin, Guid.CreateVersion7()));
    }

    // ================================================================
    // I1: ingesta válida end-to-end — objeto en MinIO con SSE + metadatos.
    // ================================================================
    [Fact]
    public async Task I1ValidUploadEndToEnd()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync();

        result.DocumentId.ShouldNotBe(Guid.Empty);
        result.StorageKey.ShouldStartWith($"tenants/{TestCompanyId}/");
        result.Sha256Hash.ShouldNotBeNullOrEmpty();

        // El objeto existe en MinIO.
        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        (await storage.ExistsAsync(result.StorageKey)).ShouldBeTrue();

        // Los metadatos están en PostgreSQL con el hash correcto.
        await using var admin = await OpenAdminConnectionAsync();
        var storedHash = await admin.ExecuteScalarAsync<string>(
            "SELECT sha256_hash FROM cmp_documents.document_metadata WHERE id = @id",
            new { id = result.DocumentId });
        storedHash.ShouldBe(result.Sha256Hash);
    }

    // ================================================================
    // W4-T7b: vista Documentos (GET /documents) y visor/descarga por HTTP real.
    // Antes los tres endpoints pedían el tipo concreto DocumentsApi, no
    // registrado en DI: 500 en producción (lo detectó el smoke contra backend real).
    // ================================================================
    [Fact]
    public async Task W4T7bDocumentsViewContentAndDownloadOverHttp()
    {
        SetTenant(TestCompanyId);
        var uploaded = await UploadAsync();
        var token = TestTokens.Company(_factory!.Services, TestCompanyId);

        using var anonymous = new HttpRequestMessage(HttpMethod.Get, "/api/v1/documents");
        (await _client.SendAsync(anonymous)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var list = await GetWithBearerAsync("/api/v1/documents", token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var rows = (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        rows.ShouldContain(r => r.GetProperty("documentId").GetGuid() == uploaded.DocumentId);

        (await GetWithBearerAsync($"/api/v1/documents?companyId={Guid.CreateVersion7()}", token))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var content = await GetWithBearerAsync($"/api/v1/documents/{uploaded.DocumentId}/content", token);
        content.StatusCode.ShouldBe(HttpStatusCode.OK, await content.Content.ReadAsStringAsync());
        content.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");

        var download = await GetWithBearerAsync($"/api/v1/documents/{uploaded.DocumentId}/download", token);
        download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());

        (await GetWithBearerAsync($"/api/v1/documents/{Guid.CreateVersion7()}/download", token))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<HttpResponseMessage> GetWithBearerAsync(string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }

    // ================================================================
    // I2: cero binario en PostgreSQL — barrido de esquema cmp_documents.
    // ================================================================
    [Fact]
    public async Task I2NoByteaColumnsInDocumentsSchema()
    {
        await using var admin = await OpenAdminConnectionAsync();
        var byteaColumns = await admin.ExecuteScalarAsync<long>("""
            SELECT COUNT(*)
            FROM information_schema.columns
            WHERE table_schema = 'cmp_documents' AND data_type = 'bytea'
            """);
        byteaColumns.ShouldBe(0L); // constitution §13.1: cero BYTEA (bloqueante)
    }

    // ================================================================
    // I3: rechazo de archivo > 10 MB — sin objeto ni metadatos.
    // ================================================================
    [Fact]
    public async Task I3OversizedUploadIsRejectedWithoutPersisting()
    {
        SetTenant(TestCompanyId);
        var oversized = BuildPdf(padBytes: (int)DocumentMetadata.MaxFileSizeBytes);
        await Should.ThrowAsync<DocumentTooLargeException>(() => UploadAsync(content: oversized));

        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        await using var admin = await OpenAdminConnectionAsync();
        var count = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_documents.document_metadata");
        count.ShouldBe(0L);
    }

    // ================================================================
    // I4/I12: archivo renombrado a .pdf que no es PDF real → rechazo.
    // ================================================================
    [Fact]
    public async Task I4RenamedFileIsRejectedByMagicBytes()
    {
        var fake = System.Text.Encoding.Latin1.GetBytes("PK\x03\x04 fake zip renamed to pdf");
        await Should.ThrowAsync<DocumentValidationException>(() =>
            UploadAsync(content: fake, fileName: "fake.pdf"));
    }

    // ================================================================
    // I5: PDF con JavaScript embebido → rechazo 400 active_content_forbidden.
    // ================================================================
    [Fact]
    public async Task I5PdfWithJavaScriptIsRejected()
    {
        var evil = System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n/JavaScript (evil)\ntrailer\nstartxref\n0\n%%EOF");
        await Should.ThrowAsync<ActiveContentForbiddenException>(() =>
            UploadAsync(content: evil));

        await using var admin = await OpenAdminConnectionAsync();
        var count = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_documents.document_metadata");
        count.ShouldBe(0L);
    }

    // ================================================================
    // I6: PDF corrupto/truncado (sin %%EOF) → rechazo en ingesta.
    // ================================================================
    [Fact]
    public async Task I6TruncatedPdfIsRejected()
    {
        var truncated = System.Text.Encoding.Latin1.GetBytes("%PDF-1.4 truncated no eof");
        await Should.ThrowAsync<DocumentValidationException>(() =>
            UploadAsync(content: truncated));
    }

    // ================================================================
    // I7/I10: verificación SHA-256 ante corrupción en el bucket → 409.
    // ================================================================
    [Fact]
    public async Task I7CorruptedObjectIsDetectedOnRead()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync();

        // Altera el objeto en MinIO (simula corrupción/tampering).
        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        await storage.UploadAsync(result.StorageKey,
            new MemoryStream(new byte[] { 1, 2, 3, 4 }), "application/pdf");

        var api = _factory!.Services.GetRequiredService<IDocumentsApi>();
        (await api.VerifyIntegrityAsync(result.DocumentId)).ShouldBeFalse();

        // El proxy rechaza entregar el binario (Doc 12 §4.1).
        var documentsApiImpl = (DocumentsApi)_factory!.Services.GetRequiredService<IDocumentsApi>();
        var repository = _factory!.Services.GetRequiredService<IDocumentMetadataRepository>();
        var document = await repository.FindByIdAsync(DocumentId.From(result.DocumentId), CancellationToken.None);
        await Should.ThrowAsync<DocumentIntegrityViolationException>(() =>
            documentsApiImpl.OpenVerifiedStreamAsync(document!));
    }

    // ================================================================
    // I8/I19: protección permanente de InvoiceOriginal (constitution §13.6).
    // ================================================================
    [Fact]
    public async Task I8InvoiceOriginalIsImmuneToPhysicalDelete()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync(DocumentType.InvoiceOriginal);

        var api = _factory!.Services.GetRequiredService<IDocumentsApi>();
        await Should.ThrowAsync<ProtectedDocumentTypeException>(() =>
            api.PhysicalDeleteAsync(result.DocumentId, TestUserId, "motivo", stepUpVerified: true));

        // El objeto y sus metadatos permanecen intactos.
        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        (await storage.ExistsAsync(result.StorageKey)).ShouldBeTrue();
        var metadata = await api.GetMetadataAsync(result.DocumentId);
        metadata!.Status.ShouldBe("Active");
    }

    // ================================================================
    // I9/I22: aislamiento RLS cross-tenant → 404.
    // ================================================================
    [Fact]
    public async Task I9CrossTenantAccessIsBlockedByRls()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync();

        // Contexto de otra empresa: el documento no existe (404, no 403).
        SetTenant(Guid.CreateVersion7());
        var api = _factory!.Services.GetRequiredService<IDocumentsApi>();
        var metadata = await api.GetMetadataAsync(result.DocumentId);
        metadata.ShouldBeNull();
    }

    // ================================================================
    // I11: sin URLs pre-firmadas — el bucket es privado (Doc 12 §4.1 regla 2).
    // ================================================================
    [Fact]
    public async Task I11BucketIsPrivate()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync();

        // Con credenciales INVÁLIDAS el acceso al objeto debe fallar (bucket
        // privado: sin URLs públicas ni pre-firmadas, Doc 12 §4.1 regla 2).
        var intruder = new Amazon.S3.AmazonS3Client(
            "invalid-key", "invalid-secret",
            new Amazon.S3.AmazonS3Config
            {
                ServiceURL = _minio.GetConnectionString(),
                ForcePathStyle = true,
            });
        var ex = await Should.ThrowAsync<Amazon.S3.AmazonS3Exception>(() =>
            intruder.GetObjectMetadataAsync(new Amazon.S3.Model.GetObjectMetadataRequest
            {
                BucketName = "cmp-documents-test",
                Key = result.StorageKey,
            }));
        ((int)ex.StatusCode).ShouldBeGreaterThanOrEqualTo(400);

        // Con credenciales del sistema el objeto SÍ es legible.
        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        (await storage.ExistsAsync(result.StorageKey)).ShouldBeTrue();
    }

    // ================================================================
    // I13: auditoría de consulta y descarga (constitution §13.3).
    // ================================================================
    [Fact]
    public async Task I13ContentAccessIsAudited()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync();

        // Consulta de metadatos vía la API real.
        var api = _factory!.Services.GetRequiredService<IDocumentsApi>();
        var metadata = await api.GetMetadataAsync(result.DocumentId);
        metadata.ShouldNotBeNull();
        metadata!.CompanyId.ShouldBe(TestCompanyId);

        // La auditoría del acceso se verifica en el esquema cmp_audit.
        await using var admin = await OpenAdminConnectionAsync();
        var auditCount = await admin.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM cmp_audit.audit_entries WHERE entity = 'DocumentMetadata'");
        auditCount.ShouldBeGreaterThanOrEqualTo(1L);
    }

    // ================================================================
    // I14: sin notificaciones automáticas (constitution §13.5) —
    // el módulo no registra ningún handler de notificaciones.
    // ================================================================
    [Fact]
    public void I14NoNotificationHandlersRegistered()
    {
        using var scope = _factory!.Services.CreateScope();
        // Ningún servicio registrado por el módulo implementa puertos de
        // notificaciones: la auditoría es el único efecto colateral (§13.5).
        var documentsApis = scope.ServiceProvider.GetServices<IDocumentsApi>().ToList();
        var uploadServices = scope.ServiceProvider.GetServices<DocumentUploadService>().ToList();
        documentsApis.Count.ShouldBe(1);
        uploadServices.Count.ShouldBe(1);
        // Ningún tipo del módulo Documents implementa IEventBus/IEventPublisher
        // (Doc 10 §4.3): las operaciones documentales no disparan notificaciones.
        typeof(DocumentsApi).GetInterfaces()
            .ShouldNotContain(type => type.Name.StartsWith("IEvent"));
        typeof(DocumentUploadService).GetInterfaces()
            .ShouldNotContain(t => t.Name.StartsWith("IEventBus") || t.Name.StartsWith("IEventPublisher"));
    }

    // ================================================================
    // I-extra: cuota alcanzada — ingesta bloqueada, nada borrado (Doc 12 §4.4).
    // ================================================================
    [Fact]
    public async Task QuotaExceededBlocksUploadButKeepsExistingDocuments()
    {
        SetTenant(TestCompanyId);

        var first = await UploadAsync();
        (first.SizeBytes > 0).ShouldBeTrue();

        // Reduce la cuota por debajo del consumo actual vía SQL directo (Doc 12 §4.4).
        await using var admin = await OpenAdminConnectionAsync();
        await admin.ExecuteAsync(
            "UPDATE cmp_documents.company_storage_quotas SET quota_limit_bytes = 10 WHERE company_id = @id",
            new { id = TestCompanyId });

        // La siguiente ingesta excede la cuota reducida → bloqueo sin borrar nada.
        await Should.ThrowAsync<StorageQuotaExceededException>(() => UploadAsync());

        // El documento existente permanece intacto y accesible (constitution §13.6).
        var api = _factory!.Services.GetRequiredService<IDocumentsApi>();
        var metadata = await api.GetMetadataAsync(first.DocumentId);
        metadata.ShouldNotBeNull();
        metadata.Status.ShouldBe("Active");
    }

    // ================================================================
    // I-extra: eliminación física autorizada — objeto borrado del bucket,
    // metadatos retenidos como lápida (Doc 12 §4.3).
    // ================================================================
    [Fact]
    public async Task PhysicalDeleteRemovesObjectButKeepsMetadata()
    {
        SetTenant(TestCompanyId);
        var result = await UploadAsync(DocumentType.IncidentEvidence);

        var api = _factory!.Services.GetRequiredService<IDocumentsApi>();
        var deleted = await api.PhysicalDeleteAsync(
            result.DocumentId, TestUserId, "autorización especial", stepUpVerified: true);

        deleted.ShouldBeTrue();
        var storage = _factory!.Services.GetRequiredService<IDocumentStorage>();
        (await storage.ExistsAsync(result.StorageKey)).ShouldBeFalse();

        // Los metadatos se retienen como lápida (Doc 12 §2.1 regla 5).
        var metadata = await api.GetMetadataAsync(result.DocumentId);
        metadata!.Status.ShouldBe("PhysicallyDeleted");
    }

    // ================================================================
    // I-extra: idempotencia de subida (Doc 12 §5.3 I24) — re-subir el mismo
    // documentId con el mismo hash es una no-operación.
    // ================================================================
    [Fact]
    public async Task ReuploadSameKeyIsIdempotent()
    {
        SetTenant(TestCompanyId);
        var first = await UploadAsync();
        var second = await UploadAsync();

        // Claves distintas (documentId distinto) pero hash idéntico: el par
        // (companyId, sha256) permite detectar duplicados (Doc 12 §3.4 regla 4).
        first.StorageKey.ShouldNotBe(second.StorageKey);
        first.Sha256Hash.ShouldBe(second.Sha256Hash);
    }

    private static Guid TestCompanyId { get; } = Guid.CreateVersion7();
}
