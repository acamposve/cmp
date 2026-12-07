using System.Text.Json;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.EventContracts;
using Cmp.BuildingBlocks.Infrastructure;
using Cmp.Modules.Identity.Domain;
using MediatR;

namespace Cmp.Modules.Identity.Application;

/// <summary>
/// Suspende una membresía Active (Doc 04 §5.4): revoca el acceso contextual a la
/// empresa y emite MembershipSuspended vía Transactional Outbox (schema
/// MembershipSuspended.v1.json). Payload sin PII.
/// </summary>
public sealed class SuspendMembershipCommandHandler(
    IGlobalUserRepository users,
    IOutboxWriter outbox)
    : ICommandHandler<SuspendMembershipCommand>
{
    public async Task<Result> Handle(SuspendMembershipCommand command, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(new UserId(command.UserId), cancellationToken);
        if (user is null)
        {
            return Result.Failure(Error.NotFound(
                "Identity.User.NotFound", "No existe un usuario con ese identificador."));
        }

        user.SuspendMembership(new MembershipId(command.MembershipId), command.Reason, DateTimeOffset.UtcNow);

        await users.UpdateAsync(user, cancellationToken);

        var membershipId = new MembershipId(command.MembershipId);

        var payload = System.Text.Json.JsonSerializer.SerializeToDocument(new
        {
            companyId = ResolveCompanyId(user, membershipId),
            userId = user.Id.Value,
            membershipId = command.MembershipId,
            suspendedAt = DateTimeOffset.UtcNow.ToString("O"),
            reason = command.Reason.Trim()
        });

        await outbox.EnqueueAsync(new IntegrationEventEnvelope(
            Guid.CreateVersion7(),
            EventType: "MembershipSuspended",
            OccurredAtUtc: DateTimeOffset.UtcNow,
            CompanyId: ResolveCompanyId(user, membershipId),
            ProductId: null,
            SchemaVersion: IntegrationEventEnvelope.CurrentSchemaVersion,
            CorrelationId: null,
            Priority: EventPriority.Normal,
            Payload: payload), cancellationToken);

        return Result.Success();
    }

    private static Guid ResolveCompanyId(GlobalUser user, MembershipId membershipId)
        => user.Memberships.First(m => m.Id == membershipId).CompanyId;
}
