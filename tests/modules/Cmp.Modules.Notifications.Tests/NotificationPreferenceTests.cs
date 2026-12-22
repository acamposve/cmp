using Cmp.Modules.Notifications.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>
/// U4 (Doc 15 §5.1 regla 3): las preferencias solo aplican a notificaciones
/// operacionales — intentar configurar una transaccional se rechaza.
/// </summary>
public sealed class NotificationPreferenceTests
{
    [Fact]
    public void CreateForOperationalTypeSucceeds()
    {
        var adminId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;

        var preference = NotificationPreference.Create(
            adminId, NotificationTypes.InvoiceOverdueSummary,
            NotificationChannel.Email, enabled: false, now);

        preference.AdminUserId.ShouldBe(adminId);
        preference.NotificationType.ShouldBe(NotificationTypes.InvoiceOverdueSummary);
        preference.Channel.ShouldBe(NotificationChannel.Email);
        preference.Enabled.ShouldBeFalse();
    }

    [Fact]
    public void CreateForTransactionalTypeThrows()
    {
        Should.Throw<InvalidOperationException>(() => NotificationPreference.Create(
            Guid.CreateVersion7(), NotificationTypes.InvoiceDueSoon,
            NotificationChannel.Email, enabled: false, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SetEnabledForOperationalTypeUpdates()
    {
        var preference = NotificationPreference.Create(
            Guid.CreateVersion7(), NotificationTypes.Renewals,
            NotificationChannel.Email, enabled: true, DateTimeOffset.UtcNow);

        var now = DateTimeOffset.UtcNow;
        preference.SetEnabled(false, now);

        preference.Enabled.ShouldBeFalse();
        preference.UpdatedAt.ShouldBe(now);
    }
}
