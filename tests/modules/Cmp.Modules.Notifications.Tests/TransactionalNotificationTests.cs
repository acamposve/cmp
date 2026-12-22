using Cmp.Modules.Notifications.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>
/// U1 (Doc 15 §5.1): las notificaciones transaccionales son obligatorias — se
/// envían SIEMPRE a todos los administradores activos, sin consultar preferencias.
/// </summary>
public sealed class TransactionalNotificationTests
{
    [Fact]
    public void TransactionalTypesAreClassifiedAsTransactional()
    {
        NotificationTypes.IsTransactional(NotificationTypes.UserInvitation).ShouldBeTrue();
        NotificationTypes.IsTransactional(NotificationTypes.InvoiceDueSoon).ShouldBeTrue();
        NotificationTypes.IsTransactional(NotificationTypes.InvoiceOverdue).ShouldBeTrue();
        NotificationTypes.IsTransactional(NotificationTypes.SuspensionImminent).ShouldBeTrue();
        NotificationTypes.IsTransactional(NotificationTypes.SuspensionExecuted).ShouldBeTrue();
        NotificationTypes.IsTransactional(NotificationTypes.Reactivation).ShouldBeTrue();
        NotificationTypes.IsTransactional(NotificationTypes.UserQuotaExceeded).ShouldBeTrue();
    }

    [Fact]
    public void OperationalTypesAreNotTransactional()
    {
        NotificationTypes.IsTransactional(NotificationTypes.InvoiceOverdueSummary).ShouldBeFalse();
        NotificationTypes.IsTransactional(NotificationTypes.DelinquencySummary).ShouldBeFalse();
        NotificationTypes.IsTransactional(NotificationTypes.UserQuotaSummary).ShouldBeFalse();
        NotificationTypes.IsTransactional(NotificationTypes.Renewals).ShouldBeFalse();
        NotificationTypes.IsTransactional(NotificationTypes.ImportErrors).ShouldBeFalse();
        NotificationTypes.IsTransactional(NotificationTypes.EventDeliveryFailures).ShouldBeFalse();
        NotificationTypes.IsTransactional(NotificationTypes.SecurityAlerts).ShouldBeFalse();
    }

    [Fact]
    public void EnqueueCreatesPendingEmailMessage()
    {
        var companyId = Guid.CreateVersion7();
        var recipient = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;

        var message = NotificationMessage.Enqueue(
            NotificationCategory.Transactional, NotificationTypes.InvoiceDueSoon,
            NotificationChannel.Email, "Factura próxima a vencer", "Cuerpo",
            companyId, recipient, null, null, now);

        message.Id.Value.ShouldNotBe(Guid.Empty);
        message.CompanyId.ShouldBe(companyId);
        message.RecipientUserId.ShouldBe(recipient);
        message.NotificationType.ShouldBe(NotificationTypes.InvoiceDueSoon);
        message.Channel.ShouldBe(NotificationChannel.Email);
        message.Category.ShouldBe(NotificationCategory.Transactional);
        message.Status.ShouldBe(NotificationDeliveryStatus.Pending);
        message.Attempts.ShouldBe(0);
    }
}
