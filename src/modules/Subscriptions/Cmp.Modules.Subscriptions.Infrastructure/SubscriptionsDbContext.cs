using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Subscriptions.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Subscriptions.Infrastructure;

/// <summary>
/// DbContext del módulo Subscriptions (Doc 01 §5.5, Doc 02 §3.4). Esquema
/// cmp_subscriptions. Multi-tenant: Subscription implementa ITenantEntity y la
/// migración aplica ENABLE + FORCE ROW LEVEL SECURITY por company_id.
/// </summary>
public sealed class SubscriptionsDbContext(DbContextOptions<SubscriptionsDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    protected override string SchemaName => "cmp_subscriptions";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== subscriptions (Doc 02 §3.4, Doc 07 §2.1) ====
        modelBuilder.Entity<Subscription>(entity =>
        {
            entity.ToTable("subscriptions");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id)
                .HasConversion(id => id.Value, value => SubscriptionId.From(value))
                .HasColumnName("id");
            entity.Property(s => s.CompanyId).HasColumnName("company_id");
            entity.Property(s => s.ProductId).HasColumnName("product_id");
            entity.Property(s => s.Cycle).HasColumnName("billing_cycle")
                .HasConversion(new EnumToStringConverter<BillingCycle>());
            entity.Property(s => s.StartDate).HasColumnName("start_date");
            entity.Property(s => s.CurrentPeriodEnd).HasColumnName("current_period_end");
            entity.Property(s => s.UserQuotaLimit).HasColumnName("user_quota_limit");
            entity.Property(s => s.Status).HasColumnName("status")
                .HasConversion(new EnumToStringConverter<SubscriptionStatus>());
            entity.Property(s => s.GracePeriodEndsAt).HasColumnName("grace_period_ends_at");
            entity.Property(s => s.CancelledAt).HasColumnName("cancelled_at");
            entity.Property(s => s.RenewalRequestedForPeriodEnd).HasColumnName("renewal_requested_for_period_end");
            entity.Property(s => s.CreatedAt).HasColumnName("created_at");

            // Módulos y capacidades contratadas como listas JSON (Doc 02 §3.4).
            entity.Property(s => s.ContractedModuleIds)
                .HasConversion(
                    ids => System.Text.Json.JsonSerializer.Serialize(ids.ToList(), System.Text.Json.JsonSerializerOptions.Default),
                    json => System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(json, System.Text.Json.JsonSerializerOptions.Default) ?? new List<Guid>())
                .HasColumnName("contracted_module_ids");
            entity.Property(s => s.ContractedCapabilityKeys)
                .HasConversion(
                    keys => System.Text.Json.JsonSerializer.Serialize(keys.ToList(), System.Text.Json.JsonSerializerOptions.Default),
                    json => System.Text.Json.JsonSerializer.Deserialize<List<string>>(json, System.Text.Json.JsonSerializerOptions.Default) ?? new List<string>())
                .HasColumnName("contracted_capability_keys");

            // Índice único parcial: una sola suscripción activa por (empresa, producto)
            // (Doc 02 §3.4 ux_subscriptions_active_per_module).
            entity.HasIndex(s => new { s.CompanyId, s.ProductId })
                .IsUnique()
                .HasFilter("status IN ('Active','GracePeriod')")
                .HasDatabaseName("ux_subscriptions_active_per_company_product");
            entity.HasIndex(s => s.CompanyId).HasDatabaseName("ix_subscriptions_company");
        });
    }
}
