using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Notifications.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Notifications.Infrastructure;

/// <summary>
/// DbContext del módulo Notifications (esquema cmp_notifications, Doc 01 §5.5).
/// Las solicitudes de notificación se conservan como historial (Doc 15 §6.2) y las
/// preferencias aplican exclusivamente a notificaciones operativas (Doc 15 §5.1).
/// Sin PII: los destinatarios se referencian por UUID v7 (Doc 15 §5.1 regla 6).
/// </summary>
public sealed class NotificationsDbContext(
    DbContextOptions<NotificationsDbContext> options,
    ITenantContextAccessor tenantAccessor)
    : CmpDbContextBase(options, tenantAccessor)
{
    public DbSet<NotificationMessage> Messages => Set<NotificationMessage>();

    public DbSet<NotificationPreference> Preferences => Set<NotificationPreference>();

    protected override string SchemaName => "cmp_notifications";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaName);

        modelBuilder.Entity<NotificationMessage>(entity =>
        {
            entity.ToTable("notification_messages");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Id).HasColumnName("id").HasConversion(id => id.Value, value => NotificationId.From(value));
            entity.Property(m => m.Category).HasColumnName("category").HasConversion<string>().HasMaxLength(20);
            entity.Property(m => m.NotificationType).HasColumnName("notification_type").HasMaxLength(60).IsRequired();
            entity.Property(m => m.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(20);
            entity.Property(m => m.CompanyId).HasColumnName("company_id");
            entity.Property(m => m.RecipientUserId).HasColumnName("recipient_user_id");
            entity.Property(m => m.Subject).HasColumnName("subject").HasMaxLength(2000).IsRequired();
            entity.Property(m => m.Body).HasColumnName("body").HasMaxLength(2000).IsRequired();
            entity.Property(m => m.RelatedEntityId).HasColumnName("related_entity_id");
            entity.Property(m => m.CorrelationId).HasColumnName("correlation_id");
            entity.Property(m => m.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20);
            entity.Property(m => m.Attempts).HasColumnName("attempts");
            entity.Property(m => m.CreatedAt).HasColumnName("created_at");
            entity.Property(m => m.DeliveredAt).HasColumnName("delivered_at");

            entity.HasIndex(m => m.Status).HasDatabaseName("ix_notifications_status");
            entity.HasIndex(m => new { m.Category, m.CreatedAt }).HasDatabaseName("ix_notifications_category_time");
            entity.HasIndex(m => m.CompanyId).HasDatabaseName("ix_notifications_company");
        });

        modelBuilder.Entity<NotificationPreference>(entity =>
        {
            entity.ToTable("notification_preferences");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).HasColumnName("id").HasConversion(id => id.Value, value => NotificationPreferenceId.From(value));
            entity.Property(p => p.AdminUserId).HasColumnName("admin_user_id");
            entity.Property(p => p.NotificationType).HasColumnName("notification_type").HasMaxLength(60).IsRequired();
            entity.Property(p => p.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(20);
            entity.Property(p => p.Enabled).HasColumnName("enabled");
            entity.Property(p => p.UpdatedAt).HasColumnName("updated_at");

            // Una sola preferencia por admin+tipo+canal (Doc 15 §5.1 regla 2).
            entity.HasIndex(p => new { p.AdminUserId, p.NotificationType, p.Channel })
                .HasDatabaseName("ux_notification_preferences_admin_type_channel")
                .IsUnique();
        });
    }
}
