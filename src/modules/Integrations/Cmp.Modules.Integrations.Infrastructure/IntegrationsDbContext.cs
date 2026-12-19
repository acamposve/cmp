using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Integrations.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Integrations.Infrastructure;

/// <summary>
/// DbContext del módulo Integrations (Doc 02 §3.9ter, Doc 09 §2): credenciales M2M
/// y techo de capacidades por producto (tablas globales sin company_id) más el
/// estado del Sync Digest por (company_id, product_id), aislado con RLS.
/// </summary>
public sealed class IntegrationsDbContext(
    DbContextOptions<IntegrationsDbContext> options,
    ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<M2mCredential> M2mCredentials => Set<M2mCredential>();
    public DbSet<ProductCapabilityApproval> CapabilityApprovals => Set<ProductCapabilityApproval>();
    public DbSet<SyncDigestState> SyncDigestStates => Set<SyncDigestState>();

    protected override string SchemaName => "cmp_integrations";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== m2m_credentials (Doc 02 §3.9ter ampliado, Doc 09 §2.1) ====
        modelBuilder.Entity<M2mCredential>(entity =>
        {
            entity.ToTable("m2m_credentials");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id)
                .HasConversion(id => id.Value, value => CredentialId.From(value))
                .HasColumnName("id");
            entity.Property(c => c.ProductId).HasColumnName("product_id");
            entity.Property(c => c.ClientId).HasColumnName("client_id");
            entity.Property(c => c.SecretHash).HasColumnName("secret_hash");
            entity.Property(c => c.RotatedSecretHash).HasColumnName("rotated_secret_hash");
            entity.Property(c => c.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<M2mCredentialStatus>());
            entity.Property(c => c.ExpiresAt).HasColumnName("expires_at");
            entity.Property(c => c.GraceRotationEndsAt).HasColumnName("grace_rotation_ends_at");
            entity.Property(c => c.CreatedAtUtc).HasColumnName("created_at");
            entity.Property(c => c.RevokedAt).HasColumnName("revoked_at");
            entity.Property(c => c.RevokedReason).HasColumnName("revoked_reason");

            entity.Property(c => c.ApprovedCapabilities).HasColumnName("approved_capabilities")
                .HasColumnType("jsonb")
                .HasConversion(
                    keys => System.Text.Json.JsonSerializer.Serialize(keys, System.Text.Json.JsonSerializerOptions.Default),
                    json => string.IsNullOrEmpty(json)
                        ? new List<string>()
                        : System.Text.Json.JsonSerializer.Deserialize<List<string>>(json, System.Text.Json.JsonSerializerOptions.Default)!);

            // Unicidad global del ClientId (Doc 09 §3.3 regla 4).
            entity.HasIndex(c => c.ClientId)
                .IsUnique()
                .HasDatabaseName("ux_m2m_credentials_client_id");

            entity.HasIndex(c => c.ProductId)
                .HasDatabaseName("ix_m2m_credentials_product");
        });

        // ==== product_capability_approvals (Doc 02 §3.9ter, Doc 09 §2.2) ====
        modelBuilder.Entity<ProductCapabilityApproval>(entity =>
        {
            entity.ToTable("product_capability_approvals");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Id)
                .HasConversion(id => id.Value, value => ProductCapabilityApprovalId.From(value))
                .HasColumnName("id");
            entity.Property(a => a.ProductId).HasColumnName("product_id");
            entity.Property(a => a.CapabilityKey).HasColumnName("capability_key");
            entity.Property(a => a.ApprovedByUserId).HasColumnName("approved_by_user_id");
            entity.Property(a => a.ApprovedAt).HasColumnName("approved_at");
            entity.Property(a => a.RevokedAt).HasColumnName("revoked_at");

            entity.HasIndex(a => new { a.ProductId, a.CapabilityKey })
                .IsUnique()
                .HasDatabaseName("ux_product_capability_approvals_product_key");
        });

        // ==== sync_digest_states (W3-T7, Doc 09 §5.3) ====
        modelBuilder.Entity<SyncDigestState>(entity =>
        {
            entity.ToTable("sync_digest_states");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id)
                .HasConversion(id => id.Value, value => SyncDigestStateId.From(value))
                .HasColumnName("id");
            entity.Property(e => e.CompanyId).HasColumnName("company_id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.StateEpoch).HasColumnName("state_epoch");
            entity.Property(e => e.PermissionsEpoch).HasColumnName("permissions_epoch");
            entity.Property(e => e.StateFingerprint).HasColumnName("state_fingerprint");
            entity.Property(e => e.PermissionsFingerprint).HasColumnName("permissions_fingerprint");
            entity.Property(e => e.LastDigest).HasColumnName("last_digest");
            entity.Property(e => e.ComputedAtUtc).HasColumnName("computed_at");
            entity.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at");

            entity.HasIndex(e => new { e.CompanyId, e.ProductId })
                .IsUnique()
                .HasDatabaseName("ux_sync_digest_states_company_product");
        });
    }
}
