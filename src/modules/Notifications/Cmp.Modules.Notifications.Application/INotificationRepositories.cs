using Cmp.Modules.Notifications.Domain;

namespace Cmp.Modules.Notifications.Application;

/// <summary>Persistencia de solicitudes de notificación (Doc 15 §5.1 regla 5).</summary>
public interface INotificationMessageRepository
{
    Task AddAsync(NotificationMessage message, CancellationToken ct = default);

    Task<NotificationMessage?> GetByIdAsync(NotificationId id, CancellationToken ct = default);

    /// <summary>Historial de notificaciones (solo CMP Admin, Doc 15 §6.2), más recientes primero.</summary>
    Task<IReadOnlyList<NotificationMessage>> ListRecentAsync(int limit, CancellationToken ct = default);

    /// <summary>Solicitudes pendientes de entrega (job del Worker, Doc 15 §5.1 regla 5).</summary>
    Task<IReadOnlyList<NotificationMessage>> ListPendingAsync(int limit, CancellationToken ct = default);

    Task UpdateAsync(NotificationMessage message, CancellationToken ct = default);
}

/// <summary>Persistencia de preferencias operativas de CMP Admin (Doc 15 §5.1 regla 2).</summary>
public interface INotificationPreferenceRepository
{
    Task<NotificationPreference?> FindAsync(Guid adminUserId, string notificationType, NotificationChannel channel, CancellationToken ct = default);

    Task<IReadOnlyList<NotificationPreference>> ListByAdminAsync(Guid adminUserId, CancellationToken ct = default);

    Task AddAsync(NotificationPreference preference, CancellationToken ct = default);

    Task UpdateAsync(NotificationPreference preference, CancellationToken ct = default);
}
