using Amazon.S3;
using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Documents.Application;
using Cmp.Modules.Documents.Domain;
using Cmp.Modules.Documents.PublicApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Cmp.Modules.Documents.Infrastructure;

/// <summary>Registro DI del módulo Documents (Doc 01 §4.1).</summary>
public static class DocumentsModuleExtensions
{
    public static IServiceCollection AddDocumentsModule(this IServiceCollection services)
    {
        services.AddScoped<DocumentsDbContext>();
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<DocumentsDbContext>());
        services.AddScoped<IDocumentMetadataRepository, DocumentMetadataRepository>();
        services.AddScoped<ICompanyStorageQuotaRepository, CompanyStorageQuotaRepository>();
        // Los endpoints de descarga/listado usan operaciones del tipo concreto que no
        // forman parte de la API pública: misma instancia por scope para ambos.
        services.AddScoped<DocumentsApi>();
        services.AddScoped<IDocumentsApi>(sp => sp.GetRequiredService<DocumentsApi>());
        services.AddScoped<DocumentUploadService>();

        // Object Storage S3/MinIO (constitution §13.1): credenciales desde configuración
        // (Secret Manager en producción, Doc 12 §2.4 regla 4).
        services.AddSingleton(sp =>
            sp.GetRequiredService<IConfiguration>().GetSection("Documents:Storage").Get<DocumentStorageOptions>()
            ?? new DocumentStorageOptions());
        services.AddSingleton<IAmazonS3>(sp =>
        {
            var options = sp.GetRequiredService<DocumentStorageOptions>();
            var config = new AmazonS3Config
            {
                ServiceURL = options.ServiceUrl,
                ForcePathStyle = options.ForcePathStyle,
            };
            return new AmazonS3Client(options.AccessKey, options.SecretKey, config);
        });
        services.AddSingleton<IDocumentStorage, S3DocumentStorage>();

        // El pipeline real (Infrastructure) alimenta el proxy de Application.
        PdfValidationPipelineProxy.ValidateAsync = async (stream, contentType, ct) =>
        {
            var result = await PdfValidationPipeline.ValidateAndHashAsync(stream, contentType, ct);
            return (result.Sha256Hash, result.SizeBytes);
        };

        return services;
    }
}
