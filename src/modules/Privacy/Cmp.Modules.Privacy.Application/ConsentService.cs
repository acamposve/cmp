using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Privacy.Domain;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Privacy.Application;

/// <summary>Comando de otorgamiento de consentimiento (Doc 13 §5.2: POST /consents).</summary>
public sealed record GrantConsentCommand(
    Guid UserId,
    Guid? CompanyId,
    string Purpose,
    LegalBasis LegalBasis,
    string TextVersion,
    string? IpAddress,
    string? UserAgent,
    Guid? EvidenceDocumentId);

/// <summary>Comando de revocación (Doc 13 §5.2: POST /consents/{id}/revoke).</summary>
public sealed record RevokeConsentCommand(
    Guid ConsentId,
    Guid ActorUserId,
    string ReasonCode,
    string? IpAddress,
    string? UserAgent);

/// <summary>
/// Servicio de aplicación de consentimientos (Doc 13 §2.1 y §5.2): otorgamiento,
/// revocación sin borrado de evidencia y consultas. Toda operación se audita
/// (constitution §16.3, categoría Identity).
/// </summary>
public sealed partial class ConsentService(
    IConsentRepository consents,
    IAuditRecorder audit,
    TimeProvider clock,
    ILogger<ConsentService> logger)
{
    /// <summary>Otorga un consentimiento (Doc 13 §2.1): falla si ya existe uno vigente
    /// para la misma finalidad (re-otorgamiento exige revocación previa, regla 6).</summary>
    public async Task<Result<ConsentRecord>> GrantAsync(GrantConsentCommand command, CancellationToken ct = default)
    {
        if (await consents.GetActiveByUserAndPurposeAsync(command.UserId, command.Purpose, ct) is not null)
        {
            return Result.Failure<ConsentRecord>(Error.Conflict(
                "Privacy.Consent.AlreadyActive",
                "Ya existe un consentimiento vigente para esa finalidad; revóquelo antes de otorgar de nuevo."));
        }

        var consent = ConsentRecord.Grant(
            command.UserId,
            command.CompanyId,
            command.Purpose,
            command.LegalBasis,
            command.TextVersion,
            new ConsentOrigin(command.IpAddress, command.UserAgent),
            clock.GetUtcNowMicros(),
            command.EvidenceDocumentId);

        await consents.AddAsync(consent, ct);
        await AuditConsentAsync(consent, "Privacy.Consent.Granted", ct);
        return Result<ConsentRecord>.Success(consent);
    }

    /// <summary>
    /// Revocación (Doc 13 §2.1 regla 2, constitution §16.2): agrega la transición
    /// Revoked al historial append-only; el registro de otorgamiento, su TextVersion,
    /// su origen y su evidencia permanecen intactos para siempre.
    /// </summary>
    public async Task<Result<ConsentRecord>> RevokeAsync(RevokeConsentCommand command, CancellationToken ct = default)
    {
        var consent = await consents.GetByIdAsync(ConsentId.From(command.ConsentId), ct);
        if (consent is null)
        {
            return Result.Failure<ConsentRecord>(Error.NotFound(
                "Privacy.Consent.NotFound",
                "El consentimiento indicado no existe."));
        }

        if (consent.Status == ConsentStatus.Revoked)
        {
            return Result.Failure<ConsentRecord>(Error.Conflict(
                "Privacy.Consent.AlreadyRevoked",
                "El consentimiento ya está revocado; la evidencia histórica permanece intacta."));
        }

        consent.Revoke(clock.GetUtcNowMicros(), command.ReasonCode, new ConsentOrigin(command.IpAddress, command.UserAgent));
        await AuditConsentAsync(consent, "Privacy.Consent.Revoked", ct);
        return Result<ConsentRecord>.Success(consent);
    }

    /// <summary>Consentimientos (vigentes e históricos) de un usuario (Doc 13 §5.2: GET /consents).</summary>
    public async Task<IReadOnlyList<ConsentRecord>> ListByUserAsync(Guid userId, CancellationToken ct = default) =>
        await consents.ListByUserAsync(userId, ct);

    private async Task AuditConsentAsync(ConsentRecord consent, string operation, CancellationToken ct)
    {
        try
        {
            await audit.RecordAsync(new AuditEntryDraft(
                AuditEventCategory.Identity,
                AuditEventActorType.User,
                consent.UserId,
                consent.CompanyId,
                operation,
                "ConsentRecord",
                consent.Id.Value,
                BeforeState: null,
                AfterState: System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
                {
                    purpose = consent.Purpose,
                    legalBasis = consent.LegalBasis.ToString(),
                    textVersion = consent.TextVersion,
                    status = consent.Status.ToString(),
                })),
                new AuditEventOrigin(consent.Origin.IpAddress, consent.Origin.UserAgent, "cmp-api"),
                CorrelationId: null), ct);
        }
        catch (Exception ex)
        {
            // La auditoría es fail-closed en el puerto (Doc 11 §3.1): un fallo de
            // sanitización debe abortar la operación; aquí solo registramos fallos
            // técnicos inesperados del recorder.
            LogAuditUnexpected(ex);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Unexpected failure while recording privacy consent audit entry.")]
    private partial void LogAuditUnexpected(Exception exception);
}
