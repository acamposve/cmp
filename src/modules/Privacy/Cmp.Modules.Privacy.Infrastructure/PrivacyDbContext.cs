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
    public DbSet<LegalHold> LegalHolds => Set<LegalHold>();
    public DbSet<ShreddingExecution> ShreddingExecutions => Set<ShreddingExecution>();

    protected override string SchemaName => "cmp_privacy";

    /// <summary>
    /// Sincroniza las transiciones append-only antes de guardar: el historial del
    /// agregado NO es una navegación EF (los records de dominio son inmutables), así
    /// que cualquier transición presente en el agregado rastreado y ausente en las
    /// filas de persistencia se agrega aquí (insert-only: nunca se actualizan ni
    /// borran transiciones existentes, Doc 13 §2.2).
    /// </summary>
    private void SyncAppendOnlyTransitions()
    {
        var knownConsentTransitions = ChangeTracker.Entries<ConsentTransitionRow>()
            .Select(e => e.Entity.TransitionId)
            .ToHashSet();

        foreach (var consent in ChangeTracker.Entries<ConsentRecord>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Select(e => e.Entity)
            .ToList()) // snapshot: Add() muta el ChangeTracker durante la iteración
        {
            foreach (var transition in consent.History)
            {
                if (knownConsentTransitions.Add(transition.TransitionId))
                {
                    ConsentTransitions.Add(ConsentTransitionRow.FromDomain(transition));
                }
            }
        }

        var knownRequestTransitions = ChangeTracker.Entries<RequestTransitionRow>()
            .Select(e => e.Entity.TransitionId)
            .ToHashSet();

        foreach (var request in ChangeTracker.Entries<DataSubjectRequest>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Select(e => e.Entity)
            .ToList()) // snapshot: Add() muta el ChangeTracker durante la iteración
        {
            foreach (var transition in request.History)
            {
                if (knownRequestTransitions.Add(transition.TransitionId))
                {
                    RequestTransitions.Add(RequestTransitionRow.FromDomain(transition));
                }
            }
        }
    }

    public override int SaveChanges()
    {
        SyncAppendOnlyTransitions();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SyncAppendOnlyTransitions();
        return base.SaveChangesAsync(cancellationToken);
    }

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
            entity.Property(c => c.Origin).HasColumnName("origin").HasColumnType("jsonb")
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

            // El historial append-only NO se mapea como navegación EF: las
            // transiciones son registros inmutables del dominio que el repositorio
            // persiste e hidrata explícitamente vía ConsentTransitionRow
            // (mismo patrón que el outbox: filas de persistencia separadas).
            entity.Ignore(c => c.History);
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
            entity.Property(t => t.Origin).HasColumnName("origin").HasColumnType("jsonb")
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

            // Igual que consent_records: historial hidratado por el repositorio
            // vía RequestTransitionRow, no como navegación EF.
            entity.Ignore(r => r.History);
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

        // ==== legal_holds (Doc 13 §4.2) ====
        modelBuilder.Entity<LegalHold>(entity =>
        {
            entity.ToTable("legal_holds");
            entity.HasKey(h => h.Id);
            entity.Property(h => h.Id)
                .HasConversion(id => id.Value, value => LegalHoldId.From(value))
                .HasColumnName("hold_id");
            entity.Property(h => h.UserId).HasColumnName("user_id");
            entity.Property(h => h.CompanyId).HasColumnName("company_id");
            entity.Property(h => h.HoldType).HasColumnName("hold_type")
                .HasConversion(new EnumToStringConverter<LegalHoldType>());
            entity.Property(h => h.Reason).HasColumnName("reason");
            entity.Property(h => h.CreatedAtUtc).HasColumnName("created_at");
            entity.Property(h => h.ExpiresAtUtc).HasColumnName("expires_at");
            entity.Property(h => h.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<LegalHoldStatus>());
            entity.Property(h => h.ReleasedAtUtc).HasColumnName("released_at");
            entity.Property(h => h.ReleasedByUserId).HasColumnName("released_by_user_id");

            entity.HasIndex(h => h.UserId)
                .HasDatabaseName("ix_legal_holds_user");
            entity.HasIndex(h => h.Status)
                .HasDatabaseName("ix_legal_holds_status");
        });

        // ==== shredding_executions (append-only, Doc 13 §4.1 paso 5) ====
        modelBuilder.Entity<ShreddingExecution>(entity =>
        {
            entity.ToTable("shredding_executions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id)
                .HasConversion(id => id.Value, value => ShreddingExecutionId.From(value))
                .HasColumnName("execution_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.RequestId).HasColumnName("request_id");
            entity.Property(e => e.ExecutedAtUtc).HasColumnName("executed_at");
            entity.Property(e => e.ExecutedByUserId).HasColumnName("executed_by_user_id");
            entity.Property(e => e.Verification).HasColumnName("verification")
                .HasConversion(new EnumToStringConverter<ShreddingVerification>());
            entity.Property(e => e.KeysDestroyed).HasColumnName("keys_destroyed");
            entity.Property(e => e.EvidenceNotes).HasColumnName("evidence_notes");

            entity.HasIndex(e => e.UserId)
                .HasDatabaseName("ix_shredding_executions_user");
        });
    }
}
