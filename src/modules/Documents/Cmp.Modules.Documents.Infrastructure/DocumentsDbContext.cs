using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Documents.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Documents.Infrastructure;

/// <summary>
/// DbContext del módulo Documents (Doc 01 §5.5, Doc 12 §2.2): solo metadatos,
/// cero BYTEA (constitution §13.1). Tablas multi-tenant con RLS por company_id.
/// </summary>
public sealed class DocumentsDbContext(DbContextOptions<DocumentsDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<DocumentMetadata> Documents => Set<DocumentMetadata>();
    public DbSet<CompanyStorageQuota> Quotas => Set<CompanyStorageQuota>();

    protected override string SchemaName => "cmp_documents";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== document_metadata (Doc 12 §2.2, Doc 02 §3.9) ====
        modelBuilder.Entity<DocumentMetadata>(entity =>
        {
            entity.ToTable("document_metadata");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Id)
                .HasConversion(id => id.Value, value => DocumentId.From(value))
                .HasColumnName("id");
            entity.Property(d => d.CompanyId).HasColumnName("company_id");
            entity.Property(d => d.StorageKey).HasColumnName("storage_key").IsRequired();
            entity.Property(d => d.FileName).HasColumnName("file_name").IsRequired();
            entity.Property(d => d.FileExtension).HasColumnName("file_extension").IsRequired();
            entity.Property(d => d.MimeType).HasColumnName("mime_type").IsRequired();
            entity.Property(d => d.SizeBytes).HasColumnName("size_bytes");
            entity.Property(d => d.Sha256Hash).HasColumnName("sha256_hash")
                .HasColumnType("char(64)").IsRequired();
            entity.Property(d => d.Type).HasColumnName("document_type")
                .HasConversion(new EnumToStringConverter<DocumentType>());
            entity.Property(d => d.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<DocumentStatus>());
            entity.Property(d => d.UploadedByUserId).HasColumnName("uploaded_by_user_id");
            entity.Property(d => d.CreatedAt).HasColumnName("created_at");
            entity.Property(d => d.ArchivedAt).HasColumnName("archived_at");
            entity.Property(d => d.PhysicallyDeletedAt).HasColumnName("physically_deleted_at");
            entity.Property(d => d.PhysicallyDeletedBy).HasColumnName("physically_deleted_by");

            entity.HasIndex(d => d.StorageKey).IsUnique();
            entity.HasIndex(d => new { d.CompanyId, d.Type, d.Status });
        });

        // ==== company_storage_quotas (Doc 12 §4.4) ====
        modelBuilder.Entity<CompanyStorageQuota>(entity =>
        {
            entity.ToTable("company_storage_quotas");
            // La clave primaria ES el company_id (una cuota por empresa). El Id
            // heredado de AggregateRoot<Guid> se mapea como sombra a company_id;
            // CompanyId (ITenantEntity) es la propiedad consultable (RLS).
            entity.Property(q => q.CompanyId).HasColumnName("company_id");
            entity.HasKey(q => q.CompanyId);
            entity.Ignore(q => q.Id);
            entity.Property(q => q.QuotaLimitBytes).HasColumnName("quota_limit_bytes");
            entity.Property(q => q.UsedBytes).HasColumnName("used_bytes");
            entity.Property(q => q.LastAlertThreshold).HasColumnName("last_alert_threshold")
                .HasConversion(new EnumToStringConverter<QuotaAlertThreshold>());
        });
    }
}
