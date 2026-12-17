using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.BillingDocuments.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.BillingDocuments.Infrastructure;

/// <summary>
/// DbContext del módulo BillingDocuments (Doc 01 §5.5, Doc 02 §3.5). Esquema
/// cmp_billing. Multi-tenant: Invoice e InvoiceItem implementan ITenantEntity y
/// la migración aplica ENABLE + FORCE ROW LEVEL SECURITY por company_id.
/// </summary>
public sealed class BillingDocumentsDbContext(
    DbContextOptions<BillingDocumentsDbContext> options,
    ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceItem> InvoiceItems => Set<InvoiceItem>();
    public DbSet<InvoiceReplacement> InvoiceReplacements => Set<InvoiceReplacement>();
    public DbSet<CommercialStatusEvaluation> CommercialStatusEvaluations => Set<CommercialStatusEvaluation>();

    protected override string SchemaName => "cmp_billing";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== invoices (Doc 02 §3.5, Doc 08 §2.1) ====
        modelBuilder.Entity<Invoice>(entity =>
        {
            entity.ToTable("invoices");
            entity.HasKey(i => i.Id);
            entity.Property(i => i.Id)
                .HasConversion(id => id.Value, value => InvoiceId.From(value))
                .HasColumnName("id");
            entity.Property(i => i.CompanyId).HasColumnName("company_id");
            entity.Property(i => i.ExternalDocumentRef).HasColumnName("external_document_ref");
            entity.Property(i => i.IssuedAt).HasColumnName("issued_at");
            entity.Property(i => i.DueAt).HasColumnName("due_at");
            entity.Property(i => i.PaidAt).HasColumnName("paid_at");
            entity.Property(i => i.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<InvoiceStatus>());
            entity.Property(i => i.CreatedAt).HasColumnName("created_at");

            // Ítems como colección de entidad propia (Doc 02 §3.5).
            entity.HasMany(i => i.Items).WithOne()
                .HasForeignKey(item => item.InvoiceId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Metadata.FindNavigation(nameof(Invoice.Items))!
                .SetPropertyAccessMode(PropertyAccessMode.Field);

            // Índice líder multi-tenant (Doc 02 §3.5).
            entity.HasIndex(i => new { i.CompanyId, i.Status, i.DueAt })
                .HasDatabaseName("ix_invoices_company_status_due");

            // I-7: unicidad por empresa de referencias externas vigentes (no anuladas).
            entity.HasIndex(i => new { i.CompanyId, i.ExternalDocumentRef })
                .IsUnique()
                .HasFilter("status <> 'Anulada'")
                .HasDatabaseName("ux_invoices_company_external_ref_active");
        });

        // ==== invoice_items (Doc 02 §3.5) ====
        modelBuilder.Entity<InvoiceItem>(entity =>
        {
            entity.ToTable("invoice_items");
            entity.HasKey(i => i.Id);
            entity.Property(i => i.Id)
                .HasConversion(id => id.Value, value => InvoiceItemId.From(value))
                .HasColumnName("id");
            entity.Property(i => i.InvoiceId).HasColumnName("invoice_id")
                .HasConversion(id => id.Value, value => InvoiceId.From(value));
            entity.Property(i => i.CompanyId).HasColumnName("company_id");
            entity.Property(i => i.SubscriptionId).HasColumnName("subscription_id");
            entity.Property(i => i.ModuleId).HasColumnName("module_id");
            entity.Property(i => i.CoverageStartAt).HasColumnName("coverage_start_at");
            entity.Property(i => i.CoverageEndAt).HasColumnName("coverage_end_at");

            entity.HasIndex(i => new { i.SubscriptionId, i.CoverageStartAt, i.CoverageEndAt })
                .HasDatabaseName("ix_invoice_items_subscription");
        });

        // ==== commercial_status_evaluations (Doc 08 §5.3) ====
        modelBuilder.Entity<CommercialStatusEvaluation>(entity =>
        {
            entity.ToTable("commercial_status_evaluations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id)
                .HasConversion(id => id.Value, value => CommercialStatusEvaluationId.From(value))
                .HasColumnName("id");
            entity.Property(e => e.CompanyId).HasColumnName("company_id");
            entity.Property(e => e.EvaluationDate).HasColumnName("evaluation_date");
            entity.Property(e => e.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<CommercialStatus>());
            entity.Property(e => e.OverdueUnpaidInvoices).HasColumnName("overdue_unpaid_invoices");
            entity.Property(e => e.PendingNotDueInvoices).HasColumnName("pending_not_due_invoices");
            entity.Property(e => e.HasActiveCommercialActivity).HasColumnName("has_active_commercial_activity");
            entity.Property(e => e.ThresholdExceeded).HasColumnName("threshold_exceeded");
            entity.Property(e => e.LastEvaluatedAtUtc).HasColumnName("last_evaluated_at");

            // Clave de idempotencia (evaluation_date, company_id).
            entity.HasIndex(e => new { e.CompanyId, e.EvaluationDate })
                .IsUnique()
                .HasDatabaseName("ux_commercial_status_evaluations_company_date");
        });

        // ==== invoice_replacements (Doc 02 §3.5) ====
        modelBuilder.Entity<InvoiceReplacement>(entity =>
        {
            entity.ToTable("invoice_replacements");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Id)
                .HasConversion(id => id.Value, value => InvoiceReplacementId.From(value))
                .HasColumnName("id");
            entity.Property(r => r.OriginalInvoiceId).HasColumnName("original_invoice_id")
                .HasConversion(id => id.Value, value => InvoiceId.From(value));
            entity.Property(r => r.ReplacementInvoiceId).HasColumnName("replacement_invoice_id")
                .HasConversion(id => id.Value, value => InvoiceId.From(value));
            entity.Property(r => r.Reason).HasColumnName("reason");
            entity.Property(r => r.PerformedBy).HasColumnName("performed_by");
            entity.Property(r => r.PerformedAt).HasColumnName("performed_at");

            // 1:1 por original (Doc 02 §3.5).
            entity.HasIndex(r => r.OriginalInvoiceId)
                .IsUnique()
                .HasDatabaseName("ux_invoice_replacements_original");
        });
    }
}
