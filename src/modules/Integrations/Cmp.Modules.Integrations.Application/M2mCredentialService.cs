using System.Security.Cryptography;
using System.Text;
using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Integrations.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cmp.Modules.Integrations.Application;

/// <summary>
/// Servicio de ciclo de vida de credenciales M2M (Doc 09 §2–3): creación con
/// visualización única del secreto, rotación sin downtime (ClientId estable,
/// hasta dos secretos activos) y revocación inmediata. Toda operación se audita
/// (Doc 14) y el secreto en claro jamás se persiste, loguea o telemetriza.
/// </summary>
public sealed partial class M2mCredentialService(
    IM2mCredentialRepository credentials,
    IProductCapabilityApprovalRepository approvals,
    IM2mSecretHasher hasher,
    IUnitOfWork unitOfWork,
    IAuditRecorder audit,
    IOptions<IntegrationsOptions> options,
    TimeProvider clock,
    ILogger<M2mCredentialService> logger)
{
    /// <summary>Crea la credencial y devuelve el secreto UNA sola vez (Doc 09 §3.1).</summary>
    public async Task<Result<M2mCredentialSecretReveal>> CreateAsync(
        CreateM2mCredentialCommand command, CancellationToken ct = default)
    {
        if (command.ProductId == Guid.Empty)
        {
            return Result.Failure<M2mCredentialSecretReveal>(Error.Validation(
                "Integrations.ProductRequired", "El producto satélite es obligatorio."));
        }

        var approvedKeys = (await approvals.ListByProductAsync(command.ProductId, ct))
            .Where(a => a.IsActive(clock.GetUtcNow()))
            .Select(a => a.CapabilityKey)
            .ToList();

        var secret = hasher.GenerateSecret();
        var secretHash = hasher.Hash(secret);

        // ClientId público no secreto, único globalmente (ux_m2m_credentials_client_id).
        var clientId = $"cmp-{command.ProductId.ToString("N")[..8]}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant()}";

        var credential = M2mCredential.Create(
            command.ProductId, clientId, secretHash, approvedKeys, command.ExpiresAt, clock.GetUtcNow());

        try
        {
            await credentials.AddAsync(credential, ct);
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            return Result.Failure<M2mCredentialSecretReveal>(Error.Conflict(
                "Integrations.ClientIdDuplicated",
                "No se pudo generar un ClientId único; reintente la operación."));
        }

        await AuditAsync("integrations.credential.create", credential, command.PerformedByUserId, ct);
        LogCredentialCreated(credential.ClientId);

        return Result.Success(new M2mCredentialSecretReveal(
            credential.Id.Value,
            credential.ProductId,
            credential.ClientId,
            secret,
            VerificationHash(secret),
            credential.GraceRotationEndsAt));
    }

    /// <summary>
    /// Rotación sin downtime (Doc 09 §3.3): mismo ClientId; nuevo secreto activo de
    /// inmediato; el anterior autentica hasta now + graceHours. Re-rotar dentro de
    /// la ventana reinicia la gracia y purga el secreto anterior (regla 4).
    /// </summary>
    public async Task<Result<M2mCredentialSecretReveal>> RotateAsync(
        RotateM2mCredentialCommand command, CancellationToken ct = default)
    {
        var credential = await credentials.GetByIdAsync(CredentialId.From(command.CredentialId), ct);
        if (credential is null)
        {
            return Result.Failure<M2mCredentialSecretReveal>(Error.NotFound(
                "Integrations.CredentialNotFound", "La credencial no existe."));
        }

        if (credential.Status is M2mCredentialStatus.Revoked or M2mCredentialStatus.Expired)
        {
            return Result.Failure<M2mCredentialSecretReveal>(Error.Conflict(
                "Integrations.CredentialNotRotable",
                $"Solo una credencial Active puede rotarse (estado actual: {credential.Status})."));
        }

        var graceHours = command.GraceHours ?? options.Value.DefaultGraceHours;
        if (graceHours < 1 || graceHours > 24 * 30)
        {
            return Result.Failure<M2mCredentialSecretReveal>(Error.Validation(
                "Integrations.InvalidGraceWindow",
                "La ventana de gracia debe estar entre 1 hora y 30 días."));
        }

        var now = clock.GetUtcNow();
        var secret = hasher.GenerateSecret();
        credential.StartRotation(hasher.Hash(secret), now.AddHours(graceHours), now);

        await unitOfWork.SaveChangesAsync(ct);
        await AuditAsync("integrations.credential.rotate", credential, command.PerformedByUserId, ct);
        LogRotated(credential.ClientId, graceHours);

        return Result.Success(new M2mCredentialSecretReveal(
            credential.Id.Value,
            credential.ProductId,
            credential.ClientId,
            secret,
            VerificationHash(secret),
            credential.GraceRotationEndsAt));
    }

    /// <summary>Revocación inmediata de ambos secretos (Doc 09 §3.3 regla 3).</summary>
    public async Task<Result> RevokeAsync(RevokeM2mCredentialCommand command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            return Result.Failure(Error.Validation(
                "Integrations.RevokeReasonRequired", "El motivo de la revocación es obligatorio."));
        }

        var credential = await credentials.GetByIdAsync(CredentialId.From(command.CredentialId), ct);
        if (credential is null)
        {
            return Result.Failure(Error.NotFound(
                "Integrations.CredentialNotFound", "La credencial no existe."));
        }

        if (credential.Status == M2mCredentialStatus.Revoked)
        {
            return Result.Failure(Error.Conflict(
                "Integrations.CredentialAlreadyRevoked",
                "La credencial ya está revocada (irreversible)."));
        }

        credential.Revoke(command.Reason, clock.GetUtcNow());
        await unitOfWork.SaveChangesAsync(ct);
        await AuditAsync("integrations.credential.revoke", credential, command.PerformedByUserId, ct);
        LogRevoked(credential.ClientId);

        return Result.Success();
    }

    /// <summary>
    /// Verificación del secreto presentado (Doc 09 §3.2): hash HMAC-SHA256 con
    /// pepper y comparación en tiempo constante contra ambos hashes (Modo 2/3).
    /// </summary>
    public async Task<M2mCredential?> ValidateSecretAsync(
        string clientId, string secret, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret))
        {
            return null;
        }

        var credential = await credentials.GetByClientIdAsync(clientId, ct);
        if (credential is null)
        {
            // Tiempo constante aproximado incluso con ClientId inexistente (anti-enumeración).
            _ = hasher.Hash(secret);
            return null;
        }

        var presentedHash = hasher.Hash(secret);
        return credential.MatchesSecret(presentedHash, clock.GetUtcNow()) ? credential : null;
    }

    /// <summary>Aprobación de capacidad por producto (techo M2M, exclusiva de CMP Admin Full).</summary>
    public async Task<Result<Guid>> ApproveCapabilityAsync(
        ApproveProductCapabilityCommand command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command.CapabilityKey))
        {
            return Result.Failure<Guid>(Error.Validation(
                "Integrations.CapabilityKeyRequired", "La clave de capacidad es obligatoria."));
        }

        var existing = (await approvals.ListByProductAsync(command.ProductId, ct))
            .FirstOrDefault(a => string.Equals(a.CapabilityKey, command.CapabilityKey.Trim(), StringComparison.Ordinal));
        if (existing is not null && existing.IsActive(clock.GetUtcNow()))
        {
            return Result.Failure<Guid>(Error.Conflict(
                "Integrations.CapabilityAlreadyApproved",
                "La capacidad ya está aprobada para este producto."));
        }

        var approval = ProductCapabilityApproval.Create(
            command.ProductId, command.CapabilityKey, command.ApprovedByUserId, clock.GetUtcNow());
        await approvals.AddAsync(approval, ct);

        // El techo M2M se propaga a las credenciales existentes del producto (Doc 09 §2.2).
        var productCredentials = (await credentials.ListAsync(ct))
            .Where(c => c.ProductId == command.ProductId)
            .ToList();
        foreach (var credential in productCredentials)
        {
            var updated = credential.ApprovedCapabilities.ToList();
            updated.Add(command.CapabilityKey.Trim());
            credential.ReplaceApprovedCapabilities(updated);
        }

        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(approval.Id.Value);
    }

    private static string VerificationHash(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)))[..8]
            .ToLowerInvariant();

    private Task AuditAsync(string operation, M2mCredential credential, Guid actorId, CancellationToken ct) =>
        audit.RecordAsync(new AuditEntryDraft(
            AuditEventCategory.Security,
            AuditEventActorType.User,
            actorId == Guid.Empty ? IntegrationsSystemActor.Id : actorId,
            null,
            operation,
            "M2mCredential",
            credential.Id.Value,
            null,
            System.Text.Json.JsonSerializer.SerializeToDocument(new
            {
                clientId = credential.ClientId,
                productId = credential.ProductId,
                status = credential.Status.ToString(),
                // Jamás el secreto ni sus hashes (Doc 09 §3.1).
            }),
            new AuditEventOrigin(null, null, Environment.MachineName),
            null), ct);

    private static bool IsUniqueViolation(Exception ex) =>
        ex is InvalidOperationException
            || (ex.InnerException?.Message.Contains("unique", StringComparison.OrdinalIgnoreCase) ?? false)
            || ex.Message.Contains("unique", StringComparison.OrdinalIgnoreCase);

    private static class IntegrationsSystemActor
    {
        public static readonly Guid Id = new("00000000-0000-0000-0000-000000000009");
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "M2M credential created for product (ClientId {ClientId}); secret shown once.")]
    private partial void LogCredentialCreated(string clientId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "M2M credential rotated (ClientId {ClientId}); grace window {GraceHours} h.")]
    private partial void LogRotated(string clientId, int graceHours);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "M2M credential revoked (ClientId {ClientId}); both secrets invalidated.")]
    private partial void LogRevoked(string clientId);
}
