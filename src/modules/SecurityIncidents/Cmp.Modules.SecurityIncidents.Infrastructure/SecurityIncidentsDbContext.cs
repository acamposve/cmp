using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.SecurityIncidents.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.SecurityIncidents.Infrastructure;

/// <summary>
/// DbContext del módulo SecurityIncidents (esquema cmp_security, Doc 01 §5.5).
/// Incidentes y cronología son PERMANENTES (constitution §18.1); las señales de
/// detección se purgan a los 90 días por el Worker.
/// </summary>
public sealed class SecurityIncidentsDbContext(
    DbContextOptions<SecurityIncidentsDbContext> options,
    ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<SecurityIncident> Incidents => Set<SecurityIncident>();

    public DbSet<DetectionSignalRow> DetectionSignals => Set<DetectionSignalRow>();

    protected override string SchemaName => "cmp_security";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaName);

        modelBuilder.Entity<SecurityIncident>(entity =>
        {
            entity.ToTable("incidents");
            entity.HasKey(i => i.Id);
            entity.Property(i => i.Id).HasColumnName("id").HasConversion(id => id.Value, value => SecurityIncidentId.From(value));
            entity.Property(i => i.Title).HasColumnName("title").HasMaxLength(2000).IsRequired();
            entity.Property(i => i.Severity).HasColumnName("severity").HasConversion<string>().HasMaxLength(20);
            entity.Property(i => i.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20);
            entity.Property(i => i.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(40);
            entity.Property(i => i.AffectedCompanyId).HasColumnName("affected_company_id");
            entity.Property(i => i.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(120);
            entity.Property(i => i.AssignedToUserId).HasColumnName("assigned_to_user_id");
            entity.Property(i => i.DetectedAt).HasColumnName("detected_at");
            entity.Property(i => i.ResolvedAt).HasColumnName("resolved_at");
            entity.Property(i => i.ClosedAt).HasColumnName("closed_at");
            entity.Property(i => i.PostMortemNotes).HasColumnName("post_mortem_notes").HasMaxLength(2000);

            entity.HasIndex(i => i.Status).HasDatabaseName("ix_incidents_status");
            entity.HasIndex(i => i.Severity).HasDatabaseName("ix_incidents_severity");
            entity.HasIndex(i => i.DedupeKey).HasDatabaseName("ix_incidents_dedupe").IsUnique();

            // Cronología append-only: tabla propia con trigger anti-mutación (migración).
            entity.OwnsMany(i => i.Timeline, timeline =>
            {
                timeline.ToTable("incident_timeline");
                timeline.WithOwner().HasForeignKey("incident_id");
                timeline.Property(e => e.EntryId).HasColumnName("entry_id").ValueGeneratedNever();
                timeline.HasKey(e => e.EntryId);
                timeline.Property(e => e.OccurredAt).HasColumnName("occurred_at");
                timeline.Property(e => e.ActorId).HasColumnName("actor_id");
                timeline.Property(e => e.Entry).HasColumnName("entry").HasMaxLength(2000);
                timeline.HasIndex("incident_id").HasDatabaseName("ix_incident_timeline_incident");
            });

            // Acciones y evidencias: arrays nativos de PostgreSQL (text[] / uuid[]).
            entity.Property(i => i.ActionsTaken).HasField("_actions").HasColumnName("actions");
            entity.Property(i => i.EvidenceDocumentIds).HasField("_evidence").HasColumnName("evidence_document_ids");
        });

        modelBuilder.Entity<DetectionSignalRow>(entity =>
        {
            entity.ToTable("detection_signals");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id).HasColumnName("id");
            entity.Property(s => s.SignalType).HasColumnName("signal_type").HasMaxLength(80);
            entity.Property(s => s.ActorKey).HasColumnName("actor_key").HasMaxLength(80);
            entity.Property(s => s.CompanyId).HasColumnName("company_id");
            entity.Property(s => s.UserId).HasColumnName("user_id");
            entity.Property(s => s.OccurredAt).HasColumnName("occurred_at");
            entity.Property(s => s.CorrelationId).HasColumnName("correlation_id");
            entity.HasIndex(s => new { s.SignalType, s.OccurredAt }).HasDatabaseName("ix_signals_type_time");
        });
    }
}

/// <summary>Fila de señal de detección (tabla append-only con retención 90d).</summary>
public sealed class DetectionSignalRow
{
    public Guid Id { get; set; }

    public string SignalType { get; set; } = null!;

    public string ActorKey { get; set; } = null!;

    public Guid? CompanyId { get; set; }

    public Guid? UserId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public Guid CorrelationId { get; set; }
}
