using Cmp.BuildingBlocks.Domain;
using Cmp.Modules.Identity.PublicApi;
using Cmp.Modules.Privacy.Application;
using Microsoft.Extensions.Logging;

namespace Cmp.Modules.Privacy.Infrastructure;

/// <summary>
/// Orquestador de Crypto-Shredding (Doc 13 §4.1): adapta el puerto de aplicación
/// del módulo Privacy al contrato IIdentityPrivacyApi de Identity (Doc 04 §2.2).
/// Privacy nunca toca claves ni tablas de identidad: emite el comando y verifica.
/// </summary>
public sealed class IdentityCryptoShreddingOrchestrator(
    IIdentityPrivacyApi identityPrivacy) : ICryptoShreddingOrchestrator
{
    public async Task<Result> ShredAsync(Guid userId, CancellationToken ct = default)
    {
        var result = await identityPrivacy.ExecuteWithEvidenceAsync(userId, ct);
        if (!result.Executed)
        {
            // Doc 13 §4.1: exige cuenta Deactivated; si no, la solicitud queda
            // pendiente y el operador resuelve el bloqueo antes de reintentar.
            return Result.Failure(Error.Conflict(
                "Privacy.Shredding.NotEligible",
                "El Crypto-Shredding exige una cuenta desactivada; desactive la cuenta del titular y reintente."));
        }

        return Result.Success();
    }

    public async Task<bool> IsShreddedAsync(Guid userId, CancellationToken ct = default) =>
        await identityPrivacy.IsCryptoShreddedAsync(userId, ct);
}

/// <summary>
/// Verificador compuesto de bloqueos legales previos al Crypto-Shredding
/// (Doc 13 §4.2 regla 1): consulta el registro de bloqueos legales vigentes
/// (litigios, obligaciones fiscales, evidencias de incidentes) y el bloqueo
/// automático por representación única, consultado a Identity (Doc 04 §2.2).
/// Fail-closed: ante duda, bloquea.
/// </summary>
public sealed class CompositeLegalHoldProvider(
    ILegalHoldRepository holdsRepository,
    IIdentityPrivacyApi identityPrivacy,
    TimeProvider clock) : ILegalHoldProvider
{
    /// <summary>Devuelve el motivo del bloqueo vigente (sin PII) o null si no hay bloqueo.</summary>
    public async Task<string?> GetActiveLegalHoldReasonAsync(Guid userId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();

        // 1. Bloqueos registrados en el registro de bloqueos legales (Doc 13 §4.2).
        var activeHolds = await holdsRepository.ListActiveByUserAsync(userId, now, ct);
        if (activeHolds.Count > 0)
        {
            var hold = activeHolds[0];
            return $"Bloqueo legal vigente ({hold.HoldType}): {hold.Reason}";
        }

        // 2. Bloqueo automático: usuario único representante de una empresa (Doc 13 §4.2).
        if (await identityPrivacy.IsSoleActiveRepresentativeAsync(userId, ct))
        {
            return "El titular es el único representante activo de una empresa; "
                + "la ejecución queda pendiente hasta que se designe otro representante o la empresa se disuelva.";
        }

        return null;
    }
}
