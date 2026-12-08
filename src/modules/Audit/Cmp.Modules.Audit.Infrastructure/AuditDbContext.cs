using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Audit.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Audit.Infrastructure;

/// <summary>
/// DbContext del módulo Audit (Doc 11 §2.2, Doc 01 §5.5). Esquema cmp_audit.
/// La tabla audit_entries es GLOBAL (no ITenantEntity): la escritura es global
/// y la lectura por empresa la aplica el RLS de PostgreSQL (Doc 11 §2.2 §5).
/// </summary>
public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<AuditEntry> Entries => Set<AuditEntry>();

    protected override string SchemaName => "cmp_audit";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditEntry>(builder =>
        {
            // Tabla particionada: la PK debe incluir la clave de particionamiento.
            builder.ToTable("audit_entries", t => t.HasTrigger("trg_audit_entries_append_only"));
            builder.HasKey(e => new { e.Id, e.OccurredAt });

            builder.Property(e => e.Id)
                .HasConversion(id => id.Value, value => AuditId.From(value))
                .HasColumnName("id");

            builder.Property(e => e.SequenceNumber).HasColumnName("sequence_number");
            builder.Property(e => e.OccurredAt).HasColumnName("occurred_at");
            builder.Property(e => e.Category)
                .HasConversion(c => c.ToString(), value => Enum.Parse<AuditCategory>(value))
                .HasColumnName("category").HasMaxLength(20).IsRequired();
            builder.Property(e => e.ActorType)
                .HasConversion(a => a.ToString(), value => Enum.Parse<AuditActorType>(value))
                .HasColumnName("actor_type").HasMaxLength(10).IsRequired();
            builder.Property(e => e.ActorId).HasColumnName("actor_id");
            builder.Property(e => e.CompanyId).HasColumnName("company_id");
            builder.Property(e => e.Operation).HasColumnName("operation").HasMaxLength(200).IsRequired();
            builder.Property(e => e.Entity).HasColumnName("entity").HasMaxLength(200).IsRequired();
            builder.Property(e => e.EntityId).HasColumnName("entity_id");

            builder.Property(e => e.BeforeState)
                .HasConversion(
                    document => document == null ? null : document.RootElement.ToString(),
                    value => string.IsNullOrEmpty(value) ? null : JsonDocument.Parse(value))
                .HasColumnName("before_state")
                .HasColumnType("jsonb");
            builder.Property(e => e.AfterState)
                .HasConversion(
                    document => document == null ? null : document.RootElement.ToString(),
                    value => string.IsNullOrEmpty(value) ? null : JsonDocument.Parse(value))
                .HasColumnName("after_state")
                .HasColumnType("jsonb");

            // AuditOrigin como owned (origin_ip inet, origin_user_agent, origin_host).
            builder.OwnsOne(e => e.Origin, origin =>
            {
                origin.Property(o => o.IpAddress).HasColumnName("origin_ip").HasMaxLength(45);
                origin.Property(o => o.UserAgent).HasColumnName("origin_user_agent").HasMaxLength(512);
                origin.Property(o => o.Host).HasColumnName("origin_host").HasMaxLength(100).IsRequired();
            });

            builder.Property(e => e.CorrelationId).HasColumnName("correlation_id");
            builder.Property(e => e.PreviousHash).HasColumnName("previous_hash").HasMaxLength(64).IsRequired();
            builder.Property(e => e.EntryHash).HasColumnName("entry_hash").HasMaxLength(64).IsRequired();

            builder.HasIndex(e => new { e.SequenceNumber, e.OccurredAt })
                .HasDatabaseName("ux_audit_sequence").IsUnique();
            builder.HasIndex(e => new { e.EntryHash, e.OccurredAt })
                .HasDatabaseName("ux_audit_entry_hash").IsUnique();
            builder.HasIndex(e => e.OccurredAt).HasDatabaseName("ix_audit_occurred_at");
            builder.HasIndex(e => new { e.Category, e.OccurredAt })
                .HasDatabaseName("ix_audit_category_occurred_at");
            builder.HasIndex(e => new { e.CompanyId, e.OccurredAt })
                .HasDatabaseName("ix_audit_company_occurred_at");
            builder.HasIndex(e => new { e.Entity, e.EntityId }).HasDatabaseName("ix_audit_entity");
            builder.HasIndex(e => new { e.ActorType, e.ActorId }).HasDatabaseName("ix_audit_actor");
        });

        base.OnModelCreating(modelBuilder);
    }
}
