using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>
/// Cobertura del servicio de preferencias y del adaptador del contrato público.
/// </summary>
public sealed class NotificationPreferenceServiceTests
{
    private readonly INotificationPreferenceRepository _preferences = Substitute.For<INotificationPreferenceRepository>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    private NotificationPreferenceService CreateService() =>
        new(_preferences, _audit);

    [Fact]
    public async Task UpdateAsyncCreatesPreferenceForOperationalType()
    {
        var adminId = Guid.CreateVersion7();
        _preferences.FindAsync(
                adminId, NotificationTypes.Renewals, NotificationChannel.Email,
                Arg.Any<CancellationToken>())
            .Returns((NotificationPreference?)null);

        var service = CreateService();
        var preference = await service.UpdateAsync(
            adminId, NotificationTypes.Renewals, "email", enabled: false, actorId: adminId);

        preference.Enabled.ShouldBeFalse();
        await _preferences.Received(1).AddAsync(preference, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateAsyncForTransactionalTypeThrowsAndAudits()
    {
        var adminId = Guid.CreateVersion7();
        var service = CreateService();

        await Should.ThrowAsync<InvalidOperationException>(() => service.UpdateAsync(
            adminId, NotificationTypes.InvoiceDueSoon, "email", enabled: false, actorId: adminId));

        await _audit.Received(1).RecordAsync(
            Arg.Is<AuditEntryDraft>(d => d.Operation == "notifications.preference.rejected"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateAsyncWithInvalidChannelThrows()
    {
        var service = CreateService();
        await Should.ThrowAsync<InvalidOperationException>(() => service.UpdateAsync(
            Guid.CreateVersion7(), NotificationTypes.Renewals, "sms", enabled: true, actorId: Guid.CreateVersion7()));
    }

    [Fact]
    public async Task ListAsyncReturnsPreferencesOfAdmin()
    {
        var adminId = Guid.CreateVersion7();
        _preferences.ListByAdminAsync(adminId, Arg.Any<CancellationToken>())
            .Returns(new[]
            {
                NotificationPreference.Create(
                    adminId, NotificationTypes.Renewals, NotificationChannel.Email,
                    enabled: true, DateTimeOffset.UtcNow),
            });

        var service = CreateService();
        var list = await service.ListAsync(adminId);

        list.Count.ShouldBe(1);
        list[0].NotificationType.ShouldBe(NotificationTypes.Renewals);
    }
}
