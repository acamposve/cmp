using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Privacy.Application;

/// <summary>Puerto de verificación de bloqueos legales previos al shredding (Doc 13 §4.2).</summary>
public interface ILegalHoldProvider
{
    /// <summary>Devuelve el motivo del bloqueo vigente (sin PII) o null si no hay bloqueo.</summary>
    Task<string?> GetActiveLegalHoldReasonAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Puerto de orquestación de Crypto-Shredding con Identity (Doc 13 §4.1, Doc 04 §2.2).</summary>
public interface ICryptoShreddingOrchestrator
{
    /// <summary>Ejecuta el shredding del titular: destrucción de claves en Secret Manager
    /// y purga de columnas cifradas. Idempotente: re-ejecutar es no-operación verificable.</summary>
    Task<Result> ShredAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Indica si el usuario ya fue sometido a shredding (verificación idempotente).</summary>
    Task<bool> IsShreddedAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Comando de presentación de solicitud (Doc 13 §5.2: POST /requests).</summary>
public sealed record SubmitDataSubjectRequestCommand(
    Guid UserId,
    Guid? CompanyId,
    DataSubjectRequestType RequestType,
    int SlaDays);

/// <summary>Comando de transición de solicitud con actor y operación auditada.</summary>
public sealed record RequestTransitionCommand(
    Guid RequestId,
    Guid ActorId,
    string? Notes);

/// <summary>
/// Servicio de aplicación de solicitudes de titulares (Doc 13 §2.3, §3 y §4): ciclo de
/// vida Submitted → InReview → (PendingApproval) → Completed/Rejected, validación de
/// bloqueos legales previa al Crypto-Shredding, verificación de irrecuperabilidad
/// posterior y auditoría de cada operación.
/// </summary>
public sealed partial class DataSubjectRequestService(
    IDataSubjectRequestRepository requests,
    ILegalHoldProvider legalHolds,
    ICryptoShreddingOrchestrator shredding,
    IShreddingExecutionRepository shreddingExecutions,
    IAuditRecorder audit,
    TimeProvider clock,
    ILogger<DataSubjectRequestService> logger)
{
    /// <summary>Plazo legal por defecto (Doc 13 §2.3 regla 2: 30 días, GDPR art. 12.3).</summary>
    public const int DefaultSlaDays = 30;

    /// <summary>Presentación (autoservicio o Company Admin, Doc 13 §5.2): 201 con DueAt.</summary>
    public async Task<Result<DataSubjectRequest>> SubmitAsync(
        Guid userId, Guid? companyId, DataSubjectRequestType requestType, CancellationToken ct = default)
    {
        var now = clock.GetUtcNowMicros();
        var request = DataSubjectRequest.Submit(
            userId, companyId, requestType,
            now.AddDays(DefaultSlaDays), now);

        await requests.AddAsync(request, ct);
        await AuditRequestAsync(request, "Privacy.Request.Submitted", now, ct);
        return Result<DataSubjectRequest>.Success(request);
    }

    /// <summary>Asignación de responsable (Doc 13 §5.2: POST /requests/{id}/assign).</summary>
    public async Task<Result<DataSubjectRequest>> AssignAsync(
        Guid requestId, Guid assignedToUserId, Guid actorId, CancellationToken ct = default)
    {
        var request = await requests.GetByIdAsync(DataSubjectRequestId.From(requestId), ct);
        if (request is null)
        {
            return Result.Failure<DataSubjectRequest>(Error.NotFound(
                "Privacy.Request.NotFound", "La solicitud indicada no existe."));
        }

        try
        {
            request.AssignTo(assignedToUserId, actorId, clock.GetUtcNowMicros());
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<DataSubjectRequest>(Error.Conflict(
                "Privacy.Request.InvalidTransition", ex.Message));
        }

        await AuditRequestAsync(request, "Privacy.Request.Assigned", clock.GetUtcNowMicros(), ct);
        return Result<DataSubjectRequest>.Success(request);
    }

    /// <summary>Submitted → InReview (Doc 13 §5.2: POST /requests/{id}/start-review).</summary>
    public async Task<Result<DataSubjectRequest>> StartReviewAsync(Guid requestId, Guid actorId, CancellationToken ct = default)
    {
        var request = await requests.GetByIdAsync(DataSubjectRequestId.From(requestId), ct);
        if (request is null)
        {
            return Result.Failure<DataSubjectRequest>(Error.NotFound(
                "Privacy.Request.NotFound", "La solicitud indicada no existe."));
        }

        try
        {
            request.StartReview(actorId, clock.GetUtcNowMicros());
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<DataSubjectRequest>(Error.Conflict(
                "Privacy.Request.InvalidTransition", ex.Message));
        }

        await AuditRequestAsync(request, "Privacy.Request.ReviewStarted", clock.GetUtcNowMicros(), ct);
        return Result<DataSubjectRequest>.Success(request);
    }

    /// <summary>
    /// Aprobación de Erasure/Anonymization (Doc 13 §4.1-4.2, endpoint approve-erasure):
    /// valida bloqueos legales ANTES de ejecutar; con bloqueo la solicitud pasa a
    /// PendingApproval (sin PII) y no se ejecuta el shredding.
    /// </summary>
    public async Task<Result<DataSubjectRequest>> ApproveErasureAsync(Guid requestId, Guid actorId, CancellationToken ct = default)
    {
        var request = await requests.GetByIdAsync(DataSubjectRequestId.From(requestId), ct);
        if (request is null)
        {
            return Result.Failure<DataSubjectRequest>(Error.NotFound(
                "Privacy.Request.NotFound", "La solicitud indicada no existe."));
        }

        if (request.RequestType is not (DataSubjectRequestType.Erasure or DataSubjectRequestType.Anonymization))
        {
            return Result.Failure<DataSubjectRequest>(Error.Validation(
                "Privacy.Request.NotErasure",
                "Solo las solicitudes Erasure/Anonymization se resuelven con Crypto-Shredding."));
        }

        var now = clock.GetUtcNowMicros();

        // 1. Validación previa obligatoria de bloqueos legales (Doc 13 §4.2 regla 1).
        //    Una solicitud PendingApproval puede re-presentarse a ejecución cuando el
        //    bloqueo venció o fue liberado (Doc 13 §4.2: "se ejecuta al vencer la obligación").
        var holdReason = await legalHolds.GetActiveLegalHoldReasonAsync(request.UserId, ct);
        if (holdReason is not null)
        {
            if (request.Status != DataSubjectRequestStatus.PendingApproval)
            {
                request.MarkPendingApproval(holdReason, actorId, now);
                await AuditRequestAsync(request, "Privacy.Request.LegalHold", now, ct);
            }

            return Result<DataSubjectRequest>.Success(request);
        }

        // 2. Ejecución del Crypto-Shredding orquestado con Identity (Doc 13 §4.1 paso 2).
        //    Idempotente (U10/I20): si el titular ya fue sometido a shredding, la
        //    re-ejecución es una no-operación verificable contra Identity.
        var alreadyShredded = await shredding.IsShreddedAsync(request.UserId, ct);
        if (!alreadyShredded)
        {
            var shred = await shredding.ShredAsync(request.UserId, ct);
            if (shred.IsFailure)
            {
                return Result.Failure<DataSubjectRequest>(shred.Error);
            }
        }

        // 3. Verificación de irrecuperabilidad (Doc 13 §4.1 paso 5, §4.3): fail-closed.
        //    Solo se completa la solicitud si Identity confirma claves inexistentes.
        var verified = await shredding.IsShreddedAsync(request.UserId, ct);
        if (!verified)
        {
            await RecordExecutionAsync(request, ShreddingVerification.Failed, keysDestroyed: 0, ct);
            return Result.Failure<DataSubjectRequest>(Error.Conflict(
                "Privacy.Shredding.VerificationFailed",
                "La verificación de irrecuperabilidad no confirmó el shredding; la solicitud no se completa (fail-closed)."));
        }

        // 4. Evidencia técnica append-only de la ejecución (Doc 13 §4.1 paso 5).
        await RecordExecutionAsync(request, ShreddingVerification.Verified, keysDestroyed: alreadyShredded ? 0 : 2, ct);

        // 5. Anonimización por referencia: los registros de privacidad conservan el
        //    UserId UUID v7 (ya no resoluble); la evidencia histórica sobrevive (§4.2 regla 3).
        request.Complete(
            "Crypto-Shredding ejecutado y verificado; datos anonimizados por referencia al identificador del titular.",
            actorId, now);
        await AuditRequestAsync(request, "Privacy.Request.ErasureCompleted", now, ct);
        return Result<DataSubjectRequest>.Success(request);
    }

    /// <summary>Registra la evidencia append-only de la ejecución (Doc 13 §4.1 paso 5).</summary>
    private async Task RecordExecutionAsync(
        DataSubjectRequest request,
        ShreddingVerification verification,
        int keysDestroyed,
        CancellationToken ct)
    {
        var execution = ShreddingExecution.Record(
            request.UserId,
            request.Id.Value,
            request.AssignedToUserId ?? request.UserId,
            verification,
            keysDestroyed,
            clock.GetUtcNowMicros(),
            evidenceNotes: verification == ShreddingVerification.Verified
                ? "Claves individuales destruidas en Secret Manager; columnas cifradas purgadas (Doc 04 §2.2)."
                : "La verificación posterior no confirmó el shredding; revisar Secret Manager.");

        await shreddingExecutions.AddAsync(execution, ct);
    }

    /// <summary>Resolución positiva genérica (Access/Rectification/ConsentRevocation, Doc 13 §5.2).</summary>
    public async Task<Result<DataSubjectRequest>> CompleteAsync(
        Guid requestId, string? resolutionNotes, Guid actorId, CancellationToken ct = default)
    {
        var request = await requests.GetByIdAsync(DataSubjectRequestId.From(requestId), ct);
        if (request is null)
        {
            return Result.Failure<DataSubjectRequest>(Error.NotFound(
                "Privacy.Request.NotFound", "La solicitud indicada no existe."));
        }

        var sanitized = ResolutionNotesSanitizer.Sanitize(resolutionNotes);
        if (sanitized.IsFailure)
        {
            return Result.Failure<DataSubjectRequest>(sanitized.Error);
        }

        try
        {
            request.Complete(sanitized.Value, actorId, clock.GetUtcNowMicros());
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<DataSubjectRequest>(Error.Conflict(
                "Privacy.Request.InvalidTransition", ex.Message));
        }

        await AuditRequestAsync(request, "Privacy.Request.Completed", clock.GetUtcNowMicros(), ct);
        return Result<DataSubjectRequest>.Success(request);
    }

    /// <summary>Rechazo con motivo obligatorio (Doc 13 §5.2: 400 sin motivo).</summary>
    public async Task<Result<DataSubjectRequest>> RejectAsync(
        Guid requestId, string? resolutionNotes, Guid actorId, CancellationToken ct = default)
    {
        var request = await requests.GetByIdAsync(DataSubjectRequestId.From(requestId), ct);
        if (request is null)
        {
            return Result.Failure<DataSubjectRequest>(Error.NotFound(
                "Privacy.Request.NotFound", "La solicitud indicada no existe."));
        }

        var sanitized = ResolutionNotesSanitizer.Sanitize(resolutionNotes);
        if (sanitized.IsFailure)
        {
            return Result.Failure<DataSubjectRequest>(sanitized.Error);
        }

        try
        {
            request.Reject(sanitized.Value, actorId, clock.GetUtcNowMicros());
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure<DataSubjectRequest>(Error.Conflict(
                "Privacy.Request.InvalidTransition", ex.Message));
        }

        await AuditRequestAsync(request, "Privacy.Request.Rejected", clock.GetUtcNowMicros(), ct);
        return Result<DataSubjectRequest>.Success(request);
    }

    /// <summary>Cola de solicitudes abiertas (Doc 13 §5.2: GET /requests).</summary>
    public async Task<IReadOnlyList<DataSubjectRequest>> ListOpenAsync(CancellationToken ct = default) =>
        await requests.ListOpenAsync(ct);

    /// <summary>Solicitudes de un titular (autoservicio, Doc 13 §5.2).</summary>
    public async Task<IReadOnlyList<DataSubjectRequest>> ListByUserAsync(Guid userId, CancellationToken ct = default) =>
        await requests.ListByUserAsync(userId, ct);

    private async Task AuditRequestAsync(
        DataSubjectRequest request, string operation, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await audit.RecordAsync(new AuditEntryDraft(
                AuditEventCategory.Security,
                AuditEventActorType.User,
                ActorId: request.AssignedToUserId ?? request.UserId,
                request.CompanyId,
                operation,
                "DataSubjectRequest",
                request.Id.Value,
                BeforeState: null,
                AfterState: System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
                {
                    requestType = request.RequestType.ToString(),
                    status = request.Status.ToString(),
                    slaPhase = request.SlaPhase(now).ToString(),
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
        Message = "Unexpected failure while recording data subject request audit entry.")]
    private partial void LogAuditUnexpected(Exception exception);
}
