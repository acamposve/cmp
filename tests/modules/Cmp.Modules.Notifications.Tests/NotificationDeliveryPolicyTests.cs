using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>
/// U2 (Doc 15 §5.1 regla 5): política de reintentos — máx. 5 intentos, luego
/// Dead Letter; jamás descartadas en silencio.
/// </summary>
public sealed class NotificationDeliveryPolicyTests
{
    [Fact]
    public void RegisterFailureBeforeMaxAttemptsKeepsPending()
    {
        var message = NewPendingMessage();
        var now = DateTimeOffset.UtcNow;

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var deadLettered = message.RegisterFailure(NotificationService.MaxDeliveryAttempts, now);
            deadLettered.ShouldBeFalse();
            message.Status.ShouldBe(NotificationDeliveryStatus.Pending);
        }
    }

    [Fact]
    public void RegisterFailureAtMaxAttemptsDeadLetters()
    {
        var message = NewPendingMessage();
        var now = DateTimeOffset.UtcNow;

        for (var attempt = 1; attempt < NotificationService.MaxDeliveryAttempts; attempt++)
        {
            message.RegisterFailure(NotificationService.MaxDeliveryAttempts, now);
        }

        var deadLettered = message.RegisterFailure(NotificationService.MaxDeliveryAttempts, now);
        deadLettered.ShouldBeTrue();
        message.Status.ShouldBe(NotificationDeliveryStatus.DeadLettered);
    }

    [Fact]
    public void MarkDeliveredSetsSentStatus()
    {
        var message = NewPendingMessage();
        var now = DateTimeOffset.UtcNow;

        message.MarkDelivered(now);

        message.Status.ShouldBe(NotificationDeliveryStatus.Sent);
        message.DeliveredAt.ShouldBe(now);
    }

    private static NotificationMessage NewPendingMessage() =>
        NotificationMessage.Enqueue(
            NotificationCategory.Transactional, NotificationTypes.UserInvitation,
            NotificationChannel.Email, "Invitación", "Cuerpo",
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, DateTimeOffset.UtcNow);
}
