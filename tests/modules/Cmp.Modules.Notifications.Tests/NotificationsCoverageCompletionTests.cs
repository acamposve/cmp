using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using Cmp.Modules.Notifications.PublicApi;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>Cobertura complementaria: sanitizador, historial y contrato público.</summary>
public sealed class NotificationsCoverageCompletionTests
{
    private readonly INotificationMessageRepository _messages = Substitute.For<INotificationMessageRepository>();
    private readonly INotificationPreferenceRepository _preferences = Substitute.For<INotificationPreferenceRepository>();
    private readonly ICompanyAdministratorResolver _administrators = Substitute.For<ICompanyAdministratorResolver>();
    private readonly IEmailDeliveryPort _email = Substitute.For<IEmailDeliveryPort>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    [Theory]
    [InlineData("api_key = abc123def456")]
    [InlineData("password: SuperSecreta123")]
    [InlineData("TOKEN=abc123def456ghi789")]
    [InlineData("Authorization: Bearer abc.def.ghi")]
    [InlineData("pk_test_abcdefghijklmnopqrst")]
    [InlineData("-----BEGIN CERTIFICATE-----")]
    [InlineData("4111111111111111")]
    public void SanitizeRejectsSecretAssignments(string payload)
    {
        Should.Throw<NotificationPayloadSanitizer.SanitizationException>(
            () => NotificationPayloadSanitizer.Sanitize(payload, "body"));
    }

    [Fact]
    public void SanitizeTrimsWhitespace()
    {
        var clean = NotificationPayloadSanitizer.Sanitize("  Texto con espacios  ", "body");
        clean.ShouldBe("Texto con espacios");
    }

    [Fact]
    public void SanitizeWithEmptyTextReturnsEmpty()
    {
        NotificationPayloadSanitizer.Sanitize(null, "body").ShouldBe(string.Empty);
        NotificationPayloadSanitizer.Sanitize("", "body").ShouldBe(string.Empty);
        NotificationPayloadSanitizer.Sanitize("   ", "body").ShouldBe(string.Empty);
    }

    [Fact]
    public async Task UpdatePreferenceAsyncDelegatesToService()
    {
        var adminId = Guid.CreateVersion7();
        var api = CreateApi();

        await api.UpdatePreferenceAsync(
            adminId, NotificationTypes.Renewals, "email", enabled: true);

        await _preferences.Received(1).AddAsync(
            Arg.Is<NotificationPreference>(p => p.Enabled),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendTransactionalAsyncViaApiEnqueues()
    {
        var companyId = Guid.CreateVersion7();
        var recipient = Guid.CreateVersion7();
        _administrators.GetActiveAdministratorUserIdsAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new[] { recipient });

        var api = CreateApi();
        await api.SendTransactionalAsync(new TransactionalNotification(
            CompanyId: companyId, RecipientUserId: Guid.Empty,
            NotificationType: NotificationTypes.InvoiceDueSoon,
            Subject: "Asunto", Body: "Cuerpo", RelatedEntityId: null));

        await _messages.Received(1).AddAsync(Arg.Any<NotificationMessage>(), Arg.Any<CancellationToken>());
    }

    private NotificationsApi CreateApi()
    {
        var service = new NotificationService(
            _messages, _preferences, _administrators, _email, _audit);
        var preferenceService = new NotificationPreferenceService(_preferences, _audit);
        return new NotificationsApi(service, preferenceService);
    }
}
