using Cmp.BuildingBlocks.Application;
using Cmp.Modules.Notifications.Application;
using Cmp.Modules.Notifications.Domain;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Notifications.Tests;

/// <summary>
/// U5-U7 (Doc 15 §5.1): servicio de notificaciones — fan-out transaccional a todos
/// los administradores activos, preferencias operativas y ciclo de entrega.
/// </summary>
public sealed class NotificationServiceTests
{
    private readonly INotificationMessageRepository _messages = Substitute.For<INotificationMessageRepository>();
    private readonly INotificationPreferenceRepository _preferences = Substitute.For<INotificationPreferenceRepository>();
    private readonly ICompanyAdministratorResolver _administrators = Substitute.For<ICompanyAdministratorResolver>();
    private readonly IEmailDeliveryPort _email = Substitute.For<IEmailDeliveryPort>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    private NotificationService CreateService() =>
        new(_messages, _preferences, _administrators, _email, _audit);

    [Fact]
    public async Task SendTransactionalAsyncFansOutToAllActiveAdministrators()
    {
        // U5: la notificación transaccional llega a TODOS los administradores
        // activos de la empresa (Doc 15 §5.1 regla 1), sin consultar preferencias.
        var companyId = Guid.CreateVersion7();
        var admins = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        _administrators.GetActiveAdministratorUserIdsAsync(companyId, Arg.Any<CancellationToken>())
            .Returns(admins);

        var service = CreateService();
        var message = await service.SendTransactionalAsync(
            companyId, recipientUserId: null, NotificationTypes.InvoiceDueSoon,
            "Factura próxima a vencer", "Revise su panel de facturación.",
            relatedEntityId: null, correlationId: null);

        message.Category.ShouldBe(NotificationCategory.Transactional);
        message.Channel.ShouldBe(NotificationChannel.Email);
        await _messages.Received(3).AddAsync(
            Arg.Is<NotificationMessage>(m => admins.Contains(m.RecipientUserId!.Value)),
            Arg.Any<CancellationToken>());
        await _preferences.DidNotReceiveWithAnyArgs().FindAsync(
            default, default!, default, default);
    }

    [Fact]
    public async Task SendTransactionalAsyncWithoutAdministratorsThrows()
    {
        // Fail-closed (regla 5): sin destinatarios resueltos, la transaccional
        // crítica no se descarta en silencio.
        var companyId = Guid.CreateVersion7();
        _administrators.GetActiveAdministratorUserIdsAsync(companyId, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Guid>());

        var service = CreateService();
        await Should.ThrowAsync<InvalidOperationException>(() => service.SendTransactionalAsync(
            companyId, null, NotificationTypes.SuspensionExecuted,
            "Suspensión ejecutada", "Cuerpo.", null, null));
    }

    [Fact]
    public async Task SendTransactionalAsyncWithOperationalTypeThrows()
    {
        var service = CreateService();
        await Should.ThrowAsync<InvalidOperationException>(() => service.SendTransactionalAsync(
            Guid.CreateVersion7(), null, NotificationTypes.Renewals,
            "Asunto", "Cuerpo", null, null));
    }

    [Fact]
    public async Task SendTransactionalAsyncWithSecretInBodyThrows()
    {
        // U6: sanitización fail-closed — el payload con secretos jamás se encola.
        var companyId = Guid.CreateVersion7();
        _administrators.GetActiveAdministratorUserIdsAsync(companyId, Arg.Any<CancellationToken>())
            .Returns(new[] { Guid.CreateVersion7() });

        var service = CreateService();
        await Should.ThrowAsync<InvalidOperationException>(() => service.SendTransactionalAsync(
            companyId, null, NotificationTypes.InvoiceDueSoon,
            "Asunto", "Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abc", null, null));
        await _messages.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task SendOperationalAsyncWithDisabledPreferenceReturnsNull()
    {
        // U7: preferencias SOLO para operativas — si el CMP Admin desactivó el
        // tipo+canal, la notificación no se encola (Doc 15 §5.1 regla 2).
        var adminId = Guid.CreateVersion7();
        _preferences.FindAsync(
                adminId, NotificationTypes.Renewals,
                NotificationChannel.Email, Arg.Any<CancellationToken>())
            .Returns(NotificationPreference.Create(
                adminId, NotificationTypes.Renewals, NotificationChannel.Email,
                enabled: false, DateTimeOffset.UtcNow));

        var service = CreateService();
        var result = await service.SendOperationalAsync(
            adminId, NotificationTypes.Renewals, "Email", "Asunto", "Cuerpo", null, null);

        result.ShouldBeNull();
        await _messages.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task SendOperationalAsyncWithEnabledPreferenceEnqueues()
    {
        var adminId = Guid.CreateVersion7();
        _preferences.FindAsync(
                adminId, NotificationTypes.Renewals,
                NotificationChannel.Email, Arg.Any<CancellationToken>())
            .Returns((NotificationPreference?)null);

        var service = CreateService();
        var result = await service.SendOperationalAsync(
            adminId, NotificationTypes.Renewals, "Email", "Asunto", "Cuerpo", null, null);

        result.ShouldNotBeNull();
        result.Category.ShouldBe(NotificationCategory.Operational);
        await _messages.Received(1).AddAsync(
            Arg.Is<NotificationMessage>(m => m.RecipientUserId == adminId),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeliverPendingAsyncDeliversPendingMessages()
    {
        var message = NotificationMessage.Enqueue(
            NotificationCategory.Transactional, NotificationTypes.UserInvitation,
            NotificationChannel.Email, "Invitación", "Cuerpo",
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, DateTimeOffset.UtcNow);
        _messages.ListPendingAsync(50, Arg.Any<CancellationToken>())
            .Returns(new[] { message });

        var service = CreateService();
        var summary = await service.DeliverPendingAsync(50);

        summary.Inspected.ShouldBe(1);
        summary.Delivered.ShouldBe(1);
        summary.DeadLettered.ShouldBe(0);
        message.Status.ShouldBe(NotificationDeliveryStatus.Sent);
    }

    [Fact]
    public async Task DeliverPendingAsyncWithRepeatedFailuresDeadLetters()
    {
        // U2 integrada: tras agotar los 5 intentos, la notificación pasa a Dead
        // Letter propia; jamás descartada en silencio (Doc 15 §5.1 regla 5).
        var message = NotificationMessage.Enqueue(
            NotificationCategory.Transactional, NotificationTypes.InvoiceDueSoon,
            NotificationChannel.Email, "Asunto", "Cuerpo",
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, DateTimeOffset.UtcNow);
        for (var attempt = 1; attempt < NotificationService.MaxDeliveryAttempts; attempt++)
        {
            message.RegisterFailure(NotificationService.MaxDeliveryAttempts, DateTimeOffset.UtcNow);
        }

        _messages.ListPendingAsync(50, Arg.Any<CancellationToken>())
            .Returns(new[] { message });
        _email.DeliverAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("SMTP caído")));

        var service = CreateService();
        var summary = await service.DeliverPendingAsync(50);

        summary.Inspected.ShouldBe(1);
        summary.DeadLettered.ShouldBe(1);
        message.Status.ShouldBe(NotificationDeliveryStatus.DeadLettered);
    }
}
