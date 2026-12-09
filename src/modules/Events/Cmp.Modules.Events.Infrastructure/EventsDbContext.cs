using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Events.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cmp.Modules.Events.Infrastructure;

/// <summary>
/// DbContext del módulo Events (Doc 01 §5.5): outbox, suscripciones y entregas.
/// Tablas globales (Doc 02 §3.6): sin filtro multi-tenant EF; el company_id se
/// persiste para el contexto RLS del Worker (Doc 03 §4.3).
/// </summary>
public sealed class EventsDbContext(DbContextOptions<EventsDbContext> options, ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<WebhookSubscription> Subscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> Deliveries => Set<WebhookDelivery>();

    protected override string SchemaName => "cmp_events";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ==== outbox_messages (Doc 10 §4.1) ====
        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("outbox_messages");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Id)
                .HasConversion(id => id.Value, value => OutboxMessageId.From(value))
                .HasColumnName("event_id");
            entity.Property(m => m.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(m => m.OccurredAt).HasColumnName("occurred_at");
            entity.Property(m => m.CompanyId).HasColumnName("company_id");
            entity.Property(m => m.ProductId).HasColumnName("product_id");
            entity.Property(m => m.SchemaVersion).HasColumnName("schema_version").IsRequired();
            entity.Property(m => m.CorrelationId).HasColumnName("correlation_id");
            entity.Property(m => m.Priority).HasColumnName("priority")
                .HasConversion(new EnumToNumberConverter<EventPriority, short>());
            entity.Property(m => m.PayloadJson).HasColumnName("payload")
                .HasColumnType("jsonb").IsRequired();
            entity.Property(m => m.Status).HasColumnName("status")
                .HasConversion(new EnumToNumberConverter<OutboxStatus, short>());
            entity.Property(m => m.CreatedAt).HasColumnName("created_at");
            entity.Property(m => m.DispatchedAt).HasColumnName("dispatched_at");
            entity.HasIndex(m => new { m.Status, m.Priority, m.OccurredAt });
        });

        // ==== webhook_subscriptions (Doc 10 §5.1) ====
        modelBuilder.Entity<WebhookSubscription>(entity =>
        {
            entity.ToTable("webhook_subscriptions");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id)
                .HasConversion(id => id.Value, value => WebhookSubscriptionId.From(value))
                .HasColumnName("subscription_id");
            entity.Property(s => s.ProductId).HasColumnName("product_id");
            entity.Property(s => s.TargetUrl).HasColumnName("target_url").IsRequired();
            entity.Property(s => s.EventTypesFilter).HasColumnName("event_types_filter")
                .HasColumnType("jsonb")
                .HasConversion(
                    filter => System.Text.Json.JsonSerializer.Serialize(filter, (System.Text.Json.JsonSerializerOptions?)null),
                    value => DeserializeFilter(value))
                .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<string>>(
                    (a, b) => System.Linq.Enumerable.SequenceEqual(a!, b!),
                    v => v.Aggregate(0, (hash, item) => System.HashCode.Combine(hash, item)),
                    v => v.ToList()));
            entity.Property(s => s.SigningSecretKeyId).HasColumnName("signing_secret_key_id").IsRequired();
            entity.Property(s => s.RotatedSecretKeyId).HasColumnName("rotated_secret_key_id");
            entity.Property(s => s.RotatedSecretExpiresAt).HasColumnName("rotated_secret_expires_at");
            entity.Property(s => s.IsActive).HasColumnName("is_active");
            entity.Property(s => s.CreatedAt).HasColumnName("created_at");
        });

        // ==== webhook_deliveries (Doc 10 §5.2.1) ====
        modelBuilder.Entity<WebhookDelivery>(entity =>
        {
            entity.ToTable("webhook_deliveries");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Id)
                .HasConversion(id => id.Value, value => WebhookDeliveryId.From(value))
                .HasColumnName("delivery_id");
            entity.Property(d => d.EventId).HasColumnName("event_id");
            entity.Property(d => d.SubscriptionId).HasColumnName("subscription_id");
            entity.Property(d => d.CompanyId).HasColumnName("company_id");
            entity.Property(d => d.Priority).HasColumnName("priority")
                .HasConversion(new EnumToNumberConverter<EventPriority, short>());
            entity.Property(d => d.AttemptCount).HasColumnName("attempt_count");
            entity.Property(d => d.MaxAttempts).HasColumnName("max_attempts");
            entity.Property(d => d.NextAttemptAt).HasColumnName("next_attempt_at");
            entity.Property(d => d.Status).HasColumnName("status")
                .HasConversion(new EnumToNumberConverter<DeliveryStatus, short>());
            entity.Property(d => d.LastHttpStatus).HasColumnName("last_http_status");
            entity.Property(d => d.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(d => d.DeliveredAt).HasColumnName("delivered_at");
            entity.Property(d => d.CreatedAt).HasColumnName("created_at");
            entity.HasIndex(d => new { d.Status, d.NextAttemptAt });
            entity.HasIndex(d => new { d.EventId, d.SubscriptionId }).IsUnique();
        });
    }

    /// <summary>Deserializa el filtro de eventTypes (jsonb → lista, nunca nulo).</summary>
    private static List<string> DeserializeFilter(string value) =>
        System.Text.Json.JsonSerializer.Deserialize<List<string>>(value, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<string>();
}
