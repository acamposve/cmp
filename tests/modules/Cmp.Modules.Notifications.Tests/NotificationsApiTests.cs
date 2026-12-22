using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using Cmp.Modules.Notifications.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>Adaptador del contrato público INotificationsApi (Doc 01 §4.5).</summary>
public sealed class NotificationsApiTests
{
    private readonly INotificationMessageRepository _messages = Substitute.For<INotificationMessageRepository>();
    private readonly INotificationPreferenceRepository _preferences = Substitute.For<INotificationPreferenceRepository>();
    private readonly ICompanyAdministratorResolver _administrators = Substitute.For<ICompanyAdministratorResolver>();
    private readonly IEmailDeliveryPort _email = Substitute.For<IEmailDeliveryPort>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    private NotificationsApi CreateApi()
    {
        var service = new NotificationService(
            _messages, _preferences, _administrators, _email, _audit);
        var preferenceService = new NotificationPreferenceService(_preferences, _audit);
        return new NotificationsApi(service, preferenceService);
    }

    [Fact]
    public async Task SendOperationalAsyncReturnsTrueWhenEnqueued()
    {
        var adminId = Guid.CreateVersion7();
        var api = CreateApi();

        var sent = await api.SendOperationalAsync(new OperationalNotification(
            NotificationType: NotificationTypes.Renewals, Channel: "Email",
            Subject: "Asunto", Body: "Cuerpo", CompanyId: null,
            CorrelationId: null, RecipientAdminUserId: adminId));

        sent.ShouldBeTrue();
    }

    [Fact]
    public async Task SendOperationalAsyncReturnsFalseWhenSuppressed()
    {
        var adminId = Guid.CreateVersion7();
        _preferences.FindAsync(
                adminId, NotificationTypes.Renewals, NotificationChannel.Email,
                Arg.Any<CancellationToken>())
            .Returns(NotificationPreference.Create(
                adminId, NotificationTypes.Renewals, NotificationChannel.Email,
                enabled: false, DateTimeOffset.UtcNow));

        var api = CreateApi();
        var sent = await api.SendOperationalAsync(new OperationalNotification(
            NotificationType: NotificationTypes.Renewals, Channel: "Email",
            Subject: "Asunto", Body: "Cuerpo", CompanyId: null,
            CorrelationId: null, RecipientAdminUserId: adminId));

        sent.ShouldBeFalse();
    }

    [Fact]
    public async Task GetPreferencesAsyncDelegatesToService()
    {
        var api = CreateApi();
        var list = await api.GetPreferencesAsync(Guid.CreateVersion7());
        list.ShouldBeEmpty();
    }
}
