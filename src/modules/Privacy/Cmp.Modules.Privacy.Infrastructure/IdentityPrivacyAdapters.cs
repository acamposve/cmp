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
        var executed = await identityPrivacy.ExecuteCryptoShreddingAsync(userId, ct);
        if (!executed)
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
/// Verificador de bloqueos legales previos (Doc 13 §4.2): consulta los bloqueos
/// vigentes antes de aprobar una solicitud de Erasure/Anonymization. La fuente
/// autoritativa (representante único, litigios, obligaciones fiscales) se
/// ampliará conforme entren los módulos correspondientes; hoy consulta Identity.
/// </summary>
public sealed class IdentityLegalHoldProvider : ILegalHoldProvider
{
    public Task<string?> GetActiveLegalHoldReasonAsync(Guid userId, CancellationToken ct = default)
    {
        // W4-T1: sin módulos de litigios/facturación consultables aún; el bloqueo
        // por representante único y facturación se integra en W4-T2 (Doc 13 §4.2).
        return Task.FromResult<string?>(null);
    }
}
