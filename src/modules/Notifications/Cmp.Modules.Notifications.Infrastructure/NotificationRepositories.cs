using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cmp.Modules.Notifications.Infrastructure;

/// <summary>Persistencia de solicitudes de notificación (Doc 15 §5.1 regla 5).</summary>
public sealed class NotificationMessageRepository(NotificationsDbContext context) : INotificationMessageRepository
{
    public async Task AddAsync(NotificationMessage message, CancellationToken ct = default)
    {
        await context.Messages.AddAsync(message, ct);
        await context.SaveChangesAsync(ct);
    }

    public async Task<NotificationMessage?> GetByIdAsync(NotificationId id, CancellationToken ct = default)
        => await context.Messages.FirstOrDefaultAsync(m => m.Id == id, ct);

    public async Task<IReadOnlyList<NotificationMessage>> ListRecentAsync(int limit, CancellationToken ct = default)
        => await context.Messages
            .OrderByDescending(m => m.CreatedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<NotificationMessage>> ListPendingAsync(int limit, CancellationToken ct = default)
        => await context.Messages
            .Where(m => m.Status == NotificationDeliveryStatus.Pending)
            .OrderBy(m => m.CreatedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(ct);

    public async Task UpdateAsync(NotificationMessage message, CancellationToken ct = default)
    {
        context.Messages.Update(message);
        await context.SaveChangesAsync(ct);
    }
}

/// <summary>Persistencia de preferencias operativas (Doc 15 §5.1 regla 2).</summary>
public sealed class NotificationPreferenceRepository(NotificationsDbContext context) : INotificationPreferenceRepository
{
    public async Task<NotificationPreference?> FindAsync(
        Guid adminUserId, string notificationType, NotificationChannel channel, CancellationToken ct = default)
        => await context.Preferences.FirstOrDefaultAsync(
            p => p.AdminUserId == adminUserId
                && p.NotificationType == notificationType
                && p.Channel == channel, ct);

    public async Task<IReadOnlyList<NotificationPreference>> ListByAdminAsync(Guid adminUserId, CancellationToken ct = default)
        => await context.Preferences
            .Where(p => p.AdminUserId == adminUserId)
            .OrderBy(p => p.NotificationType)
            .ThenBy(p => p.Channel)
            .ToListAsync(ct);

    public async Task AddAsync(NotificationPreference preference, CancellationToken ct = default)
    {
        await context.Preferences.AddAsync(preference, ct);
        await context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(NotificationPreference preference, CancellationToken ct = default)
    {
        context.Preferences.Update(preference);
        await context.SaveChangesAsync(ct);
    }
}
