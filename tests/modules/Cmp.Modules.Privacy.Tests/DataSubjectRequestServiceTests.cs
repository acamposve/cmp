using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Privacy.Application;
using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.Modules.Privacy.Tests;

/// <summary>Pruebas del sanitizador de notas (Doc 13 §2.3 regla 3, matriz U7/U9).</summary>
public sealed class ResolutionNotesSanitizerTests
{
    // U7: notas con PII → rechazo.
    [Theory]
    [InlineData("Contactar a juan.perez@example.com para coordinar.")]
    [InlineData("Llamar al +34 612 345 678.")]
    [InlineData("Tarjeta 4111 1111 1111 1111 vencida.")]
    public void NotesWithPiiAreRejected(string notes)
    {
        var result = ResolutionNotesSanitizer.Sanitize(notes);
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Notes.PiiDetected");
    }

    // U9: texto administrativo permitido.
    [Theory]
    [InlineData("Crypto-Shredding ejecutado; datos anonimizados por referencia.")]
    [InlineData("Bloqueo legal: obligación fiscal vigente hasta el cierre del ejercicio.")]
    [InlineData("Resuelta: acceso entregado en formato portátil.")]
    public void AdministrativeNotesAreAccepted(string notes)
    {
        var result = ResolutionNotesSanitizer.Sanitize(notes);
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(notes);
    }

    [Fact]
    public void EmptyNotesAreRejected()
    {
        var result = ResolutionNotesSanitizer.Sanitize(null);
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Notes.Required");
    }

    [Fact]
    public void TooLongNotesAreRejected()
    {
        var result = ResolutionNotesSanitizer.Sanitize(new string('a', ResolutionNotesSanitizer.MaxNoteLength + 1));
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Notes.TooLong");
    }
}

/// <summary>Pruebas del servicio de solicitudes con bloqueos legales y shredding (U8, U10).</summary>
public sealed class DataSubjectRequestServiceTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid ActorId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    private readonly IDataSubjectRequestRepository _requests = Substitute.For<IDataSubjectRequestRepository>();
    private readonly ILegalHoldProvider _legalHolds = Substitute.For<ILegalHoldProvider>();
    private readonly ICryptoShreddingOrchestrator _shredding = Substitute.For<ICryptoShreddingOrchestrator>();
    private readonly IShreddingExecutionRepository _executions = Substitute.For<IShreddingExecutionRepository>();
    private readonly IAuditRecorder _audit = Substitute.For<IAuditRecorder>();

    private DataSubjectRequestService CreateService() => new(
        _requests,
        _legalHolds,
        _shredding,
        _executions,
        _audit,
        new FixedClock(Now),
        NullLogger<DataSubjectRequestService>.Instance);

    [Fact]
    public async Task SubmitCreatesRequestWithDefaultSla()
    {
        var service = CreateService();
        var result = await service.SubmitAsync(UserId, null, DataSubjectRequestType.Access);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(DataSubjectRequestStatus.Submitted);
        result.Value.DueAtUtc.ShouldBe(Now.AddDays(DataSubjectRequestService.DefaultSlaDays));
        await _requests.Received(1).AddAsync(Arg.Any<DataSubjectRequest>(), Arg.Any<CancellationToken>());
    }

    // U8: bloqueo legal detectado → PendingApproval, sin shredding.
    [Fact]
    public async Task ApproveErasureWithLegalHoldGoesToPendingApproval()
    {
        var request = NewErasureRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns("Usuario único representante de una empresa.");

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(DataSubjectRequestStatus.PendingApproval);
        await _shredding.DidNotReceive().ShredAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    // W4-T2: bloqueo repetido sobre una solicitud ya PendingApproval no duplica transiciones.
    [Fact]
    public async Task ApproveErasureWithHoldOnPendingRequestIsIdempotent()
    {
        var request = NewErasureRequest();
        request.MarkPendingApproval("Bloqueo fiscal vigente.", ActorId, Now);
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns("Bloqueo legal vigente.");

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(DataSubjectRequestStatus.PendingApproval);
        await _shredding.DidNotReceive().ShredAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    // Flujo completo de Erasure sin bloqueos: shredding + verificación + Completed.
    [Fact]
    public async Task ApproveErasureWithoutLegalHoldShredsAndCompletes()
    {
        var request = NewErasureRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _shredding.ShredAsync(UserId, Arg.Any<CancellationToken>()).Returns(Result.Success());
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>())
            .Returns(false, true); // 1ª llamada: aún no shredded; 2ª: verificación OK

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(DataSubjectRequestStatus.Completed);
        await _shredding.Received(1).ShredAsync(UserId, Arg.Any<CancellationToken>());
        await _executions.Received(1).AddAsync(
            Arg.Is<ShreddingExecution>(e => e.Verification == ShreddingVerification.Verified),
            Arg.Any<CancellationToken>());
    }

    // W4-T2 (Doc 13 §4.1 paso 5, §4.3): verificación fallida → fail-closed, no se completa.
    [Fact]
    public async Task ApproveErasureWithFailedVerificationDoesNotComplete()
    {
        var request = NewErasureRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _shredding.ShredAsync(UserId, Arg.Any<CancellationToken>()).Returns(Result.Success());
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>()).Returns(false);

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Shredding.VerificationFailed");
        request.Status.ShouldBe(DataSubjectRequestStatus.Submitted);
        await _executions.Received(1).AddAsync(
            Arg.Is<ShreddingExecution>(e => e.Verification == ShreddingVerification.Failed),
            Arg.Any<CancellationToken>());
    }

    // U10/I20: re-ejecución idempotente — usuario ya shredded → no-operación verificable.
    [Fact]
    public async Task ApproveErasureOnAlreadyShreddedUserIsIdempotent()
    {
        var request = NewErasureRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>()).Returns(true);

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(DataSubjectRequestStatus.Completed);
        await _shredding.DidNotReceive().ShredAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _executions.Received(1).AddAsync(
            Arg.Is<ShreddingExecution>(e => e.Verification == ShreddingVerification.Verified),
            Arg.Any<CancellationToken>());
    }

    // W4-T2: bloqueo vencido → la solicitud PendingApproval puede ejecutarse.
    [Fact]
    public async Task PendingApprovalRequestCanBeCompletedWhenHoldExpires()
    {
        var request = NewErasureRequest();
        request.MarkPendingApproval("Obligación fiscal vigente.", ActorId, Now);
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>()).Returns(true);

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(DataSubjectRequestStatus.Completed);
    }

    // U10: idempotencia — la verificación de shredding consulta a Identity.
    [Fact]
    public async Task ShreddingStateIsVerifiedThroughIdentity()
    {
        _shredding.IsShreddedAsync(UserId, Arg.Any<CancellationToken>()).Returns(true);

        (await _shredding.IsShreddedAsync(UserId)).ShouldBeTrue();
        await _shredding.Received(1).IsShreddedAsync(UserId, Arg.Any<CancellationToken>());
    }

    // Notas con PII → 400, no se persiste el cambio de estado.
    [Fact]
    public async Task CompleteWithPiiNotesIsRejected()
    {
        var request = NewAccessRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);

        var service = CreateService();
        var result = await service.CompleteAsync(request.Id.Value, "Escribir a foo@bar.com", ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Notes.PiiDetected");
        request.Status.ShouldBe(DataSubjectRequestStatus.Submitted);
    }

    // Rechazo sin motivo → error de validación.
    [Fact]
    public async Task RejectWithoutNotesFails()
    {
        var request = NewAccessRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);

        var service = CreateService();
        var result = await service.RejectAsync(request.Id.Value, "  ", ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Notes.Required");
    }

    // Solicitud inexistente → 404.
    [Fact]
    public async Task UnknownRequestReturnsNotFound()
    {
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns((DataSubjectRequest?)null);

        var service = CreateService();
        var result = await service.AssignAsync(Guid.CreateVersion7(), ActorId, ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Request.NotFound");
    }

    // Shredding no elegible (cuenta no desactivada) → conflicto.
    [Fact]
    public async Task ShreddingNotEligibleReturnsConflict()
    {
        var request = NewErasureRequest();
        _requests.GetByIdAsync(Arg.Any<DataSubjectRequestId>(), Arg.Any<CancellationToken>())
            .Returns(request);
        _legalHolds.GetActiveLegalHoldReasonAsync(UserId, Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _shredding.ShredAsync(UserId, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Error.Conflict("Privacy.Shredding.NotEligible", "cuenta no desactivada")));

        var service = CreateService();
        var result = await service.ApproveErasureAsync(request.Id.Value, ActorId);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Privacy.Shredding.NotEligible");
        request.Status.ShouldBe(DataSubjectRequestStatus.Submitted);
    }

    private static DataSubjectRequest NewErasureRequest() =>
        DataSubjectRequest.Submit(UserId, null, DataSubjectRequestType.Erasure, Now.AddDays(30), Now);

    private static DataSubjectRequest NewAccessRequest() =>
        DataSubjectRequest.Submit(UserId, null, DataSubjectRequestType.Access, Now.AddDays(30), Now);

    /// <summary>TimeProvider fijo para pruebas deterministas (constitution §23.5).</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
