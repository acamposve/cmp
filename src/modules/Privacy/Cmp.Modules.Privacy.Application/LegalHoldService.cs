using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Privacy.Application;

/// <summary>
/// Comando de colocación de bloqueo legal (Doc 13 §4.2: registro de bloqueos).
/// El motivo se registra SIN PII (constitution §14, Doc 11 §3.1).
/// </summary>
public sealed record PlaceLegalHoldCommand(
    Guid UserId,
    Guid? CompanyId,
    LegalHoldType HoldType,
    string Reason,
    DateTimeOffset? ExpiresAtUtc);

/// <summary>Comando de liberación de bloqueo legal (Doc 13 §4.2).</summary>
public sealed record ReleaseLegalHoldCommand(
    Guid HoldId,
    Guid ActorUserId);

/// <summary>
/// Servicio de aplicación del registro de bloqueos legales (Doc 13 §4.2): colocación,
/// liberación y consulta. Toda operación queda auditada (constitution §16.3).
/// </summary>
public sealed partial class LegalHoldService(
    ILegalHoldRepository holds,
    IAuditRecorder audit,
    TimeProvider clock,
    ILogger<LegalHoldService> logger)
{
    /// <summary>Coloca un bloqueo legal (Privacy Admin, Doc 13 §4.2).</summary>
    public async Task<Result<LegalHold>> PlaceAsync(PlaceLegalHoldCommand command, Guid actorId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            return Result.Failure<LegalHold>(Error.Validation(
                "Privacy.LegalHold.ReasonRequired",
                "El motivo del bloqueo legal es obligatorio (sin PII)."));
        }

        var sanitized = ResolutionNotesSanitizer.Sanitize(command.Reason);
        if (sanitized.IsFailure)
        {
            return Result.Failure<LegalHold>(sanitized.Error);
        }

        var hold = LegalHold.Place(
            command.UserId,
            command.CompanyId,
            command.HoldType,
            sanitized.Value,
            clock.GetUtcNowMicros(),
            command.ExpiresAtUtc);

        await holds.AddAsync(hold, ct);
        await AuditHoldAsync(hold, "Privacy.LegalHold.Placed", ct);
        return Result<LegalHold>.Success(hold);
    }

    /// <summary>Libera un bloqueo legal (Privacy Admin); la fila se conserva como evidencia.</summary>
    public async Task<Result<LegalHold>> ReleaseAsync(Guid holdId, Guid actorId, CancellationToken ct = default)
    {
        var hold = await holds.GetByIdAsync(LegalHoldId.From(holdId), ct);
        if (hold is null)
        {
            return Result.Failure<LegalHold>(Error.NotFound(
                "Privacy.LegalHold.NotFound", "El bloqueo legal indicado no existe."));
        }

        try
        {
            hold.Release(actorId, clock.GetUtcNowMicros());
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<LegalHold>(Error.Conflict(
                "Privacy.LegalHold.AlreadyReleased", ex.Message));
        }
        catch (ArgumentException ex)
        {
            return Result.Failure<LegalHold>(Error.Validation(
                "Privacy.LegalHold.InvalidActor", ex.Message));
        }

        await holds.UpdateAsync(hold, ct);
        await AuditHoldAsync(hold, "Privacy.LegalHold.Released", ct);
        return Result<LegalHold>.Success(hold);
    }

    /// <summary>Bloqueos vigentes de un titular (Doc 13 §4.2).</summary>
    public async Task<IReadOnlyList<LegalHold>> ListActiveByUserAsync(Guid userId, CancellationToken ct = default) =>
        await holds.ListActiveByUserAsync(userId, clock.GetUtcNowMicros(), ct);

    /// <summary>Historial completo de bloqueos de un titular (evidencia de retención).</summary>
    public async Task<IReadOnlyList<LegalHold>> ListByUserAsync(Guid userId, CancellationToken ct = default) =>
        await holds.ListByUserAsync(userId, ct);

    /// <summary>Cola global de bloqueos (Privacy Admin, Doc 13 §4.2).</summary>
    public async Task<IReadOnlyList<LegalHold>> ListAllAsync(CancellationToken ct = default) =>
        await holds.ListAllAsync(ct);

    private async Task AuditHoldAsync(LegalHold hold, string operation, CancellationToken ct)
    {
        try
        {
            await audit.RecordAsync(new AuditEntryDraft(
                AuditEventCategory.Security,
                AuditEventActorType.User,
                ActorId: hold.ReleasedByUserId ?? hold.UserId,
                hold.CompanyId,
                operation,
                "LegalHold",
                hold.Id.Value,
                BeforeState: null,
                AfterState: System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
                {
                    holdType = hold.HoldType.ToString(),
                    status = hold.Status.ToString(),
                    expiresAt = hold.ExpiresAtUtc,
                })),
                new AuditEventOrigin(null, null, "cmp-api"),
                CorrelationId: null), ct);
        }
        catch (Exception ex)
        {
            LogAuditUnexpected(ex);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Unexpected failure while recording legal hold audit entry.")]
    private partial void LogAuditUnexpected(Exception exception);
}
