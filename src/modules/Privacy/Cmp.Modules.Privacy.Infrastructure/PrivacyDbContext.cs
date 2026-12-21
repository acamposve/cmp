using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Privacy.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>
/// DbContext del módulo Privacy (Doc 13 §2.2): consentimientos con historial
/// append-only y solicitudes de titulares. Tablas multi-tenant por company_id
/// (nullable) con política RLS dual (Doc 13 §2.2 regla 3).
/// </summary>
public sealed class PrivacyDbContext(
    DbContextOptions<PrivacyDbContext> options,
    ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<ConsentRecord> Consents => Set<ConsentRecord>();
    public DbSet<ConsentTransitionRow> ConsentTransitions => Set<ConsentTransitionRow>();
    public DbSet<DataSubjectRequest> Requests => Set<DataSubjectRequest>();
    public DbSet<RequestTransitionRow> RequestTransitions => Set<RequestTransitionRow>();

    protected override string SchemaName => "cmp_privacy";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== consent_records (Doc 13 §2.2) ====
        modelBuilder.Entity<ConsentRecord>(entity =>
        {
            entity.ToTable("consent_records");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id)
                .HasConversion(id => id.Value, value => ConsentId.From(value))
                .HasColumnName("consent_id");
            entity.Property(c => c.UserId).HasColumnName("user_id");
            entity.Property(c => c.CompanyId).HasColumnName("company_id");
            entity.Property(c => c.Purpose).HasColumnName("purpose");
            entity.Property(c => c.LegalBasis).HasColumnName("legal_basis")
                .HasConversion(new EnumToStringConverter<LegalBasis>());
            entity.Property(c => c.TextVersion).HasColumnName("text_version");
            entity.Property(c => c.GrantedAtUtc).HasColumnName("granted_at");
            entity.Property(c => c.Origin).HasColumnName("origin")
                .HasConversion(
                    origin => System.Text.Json.JsonSerializer.Serialize(
                        new { ip = origin.IpAddress, ua = origin.UserAgent },
                        (System.Text.Json.JsonSerializerOptions?)null),
                    json => string.IsNullOrEmpty(json)
                        ? new ConsentOrigin(null, null)
                        : System.Text.Json.JsonSerializer.Deserialize<ConsentOriginDto>(json,
                            (System.Text.Json.JsonSerializerOptions?)null)!.ToOrigin());
            entity.Property(c => c.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<ConsentStatus>());
            entity.Property(c => c.RevokedAt).HasColumnName("revoked_at");
            entity.Property(c => c.EvidenceDocumentId).HasColumnName("evidence_document_id");

            // Un consentimiento VIGENTE por (usuario, finalidad) (Doc 13 §2.2).
            entity.HasIndex(c => new { c.UserId, c.Purpose })
                .IsUnique()
                .HasDatabaseName("ux_consent_user_purpose")
                .HasFilter("status = 'Active'");

            // Historial append-only mapeado como propiedad de colección privada.
            entity.HasMany(c => c.History)
                .WithOne()
                .HasForeignKey("consent_id")
                .OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(c => c.History).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        // ==== consent_transitions (append-only, Doc 13 §2.2) ====
        modelBuilder.Entity<ConsentTransitionRow>(entity =>
        {
            entity.ToTable("consent_transitions");
            entity.HasKey(t => t.TransitionId);
            entity.Property(t => t.TransitionId).HasColumnName("transition_id");
            entity.Property(t => t.ConsentId).HasColumnName("consent_id");
            entity.Property(t => t.FromStatus).HasColumnName("from_status");
            entity.Property(t => t.ToStatus).HasColumnName("to_status");
            entity.Property(t => t.OccurredAtUtc).HasColumnName("occurred_at");
            entity.Property(t => t.TextVersion).HasColumnName("text_version");
            entity.Property(t => t.Origin).HasColumnName("origin")
                .HasConversion(
                    o => System.Text.Json.JsonSerializer.Serialize(
                        new { ip = o.IpAddress, ua = o.UserAgent },
                        (System.Text.Json.JsonSerializerOptions?)null),
                    json => string.IsNullOrEmpty(json)
                        ? new ConsentOrigin(null, null)
                        : System.Text.Json.JsonSerializer.Deserialize<ConsentOriginDto>(json,
                            (System.Text.Json.JsonSerializerOptions?)null)!.ToOrigin());
            entity.Property(t => t.EvidenceDocumentId).HasColumnName("evidence_document_id");
            entity.Property(t => t.ReasonCode).HasColumnName("reason_code");
        });

        // ==== data_subject_requests (Doc 13 §2.3) ====
        modelBuilder.Entity<DataSubjectRequest>(entity =>
        {
            entity.ToTable("data_subject_requests");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Id)
                .HasConversion(id => id.Value, value => DataSubjectRequestId.From(value))
                .HasColumnName("request_id");
            entity.Property(r => r.UserId).HasColumnName("user_id");
            entity.Property(r => r.CompanyId).HasColumnName("company_id");
            entity.Property(r => r.RequestType).HasColumnName("request_type")
                .HasConversion(new EnumToStringConverter<DataSubjectRequestType>());
            entity.Property(r => r.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<DataSubjectRequestStatus>());
            entity.Property(r => r.AssignedToUserId).HasColumnName("assigned_to_user_id");
            entity.Property(r => r.SubmittedAtUtc).HasColumnName("submitted_at");
            entity.Property(r => r.DueAtUtc).HasColumnName("due_at");
            entity.Property(r => r.ResolvedAtUtc).HasColumnName("resolved_at");
            entity.Property(r => r.ResolutionNotes).HasColumnName("resolution_notes");

            entity.HasMany(r => r.History)
                .WithOne()
                .HasForeignKey("request_id")
                .OnDelete(DeleteBehavior.Cascade);
            entity.Navigation(r => r.History).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        // ==== request_transitions (append-only, Doc 13 §2.3) ====
        modelBuilder.Entity<RequestTransitionRow>(entity =>
        {
            entity.ToTable("request_transitions");
            entity.HasKey(t => t.TransitionId);
            entity.Property(t => t.TransitionId).HasColumnName("transition_id");
            entity.Property(t => t.RequestId).HasColumnName("request_id");
            entity.Property(t => t.Kind).HasColumnName("kind")
                .HasConversion(new EnumToStringConverter<RequestTransitionKind>());
            entity.Property(t => t.FromStatus).HasColumnName("from_status");
            entity.Property(t => t.ToStatus).HasColumnName("to_status");
            entity.Property(t => t.AssignedToUserId).HasColumnName("assigned_to_user_id");
            entity.Property(t => t.ActorId).HasColumnName("actor_id");
            entity.Property(t => t.OccurredAtUtc).HasColumnName("occurred_at");
            entity.Property(t => t.Notes).HasColumnName("notes");
        });
    }
}
