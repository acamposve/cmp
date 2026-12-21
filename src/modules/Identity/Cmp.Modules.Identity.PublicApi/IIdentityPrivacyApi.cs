namespace Cmp.Modules.Identity.PublicApi;

/// <summary>
/// Contrato interno del módulo Identity para el módulo Privacy (Doc 04 §2.2,
/// Doc 13 §4): orquestación del Crypto-Shredding desde las solicitudes de
/// eliminación/anonimización (constitution §16.2). No expone PII.
/// </summary>
public interface IIdentityPrivacyApi
{
    /// <summary>
    /// Ejecuta el borrado criptográfico del usuario: destruye la clave individual
    /// en el Secret Manager y purga las columnas cifradas. Exige cuenta
    /// Deactivated; irreversible. Devuelve false si el usuario no existe o no está
    /// desactivado (el motivo detallado queda en el resultado del comando interno).
    /// </summary>
    Task<bool> ExecuteCryptoShreddingAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Ejecuta el Crypto-Shredding devolviendo evidencia técnica sin PII (Doc 13
    /// §4.1 paso 5): número de claves individuales destruidas (0 si ya estaba
    /// sometido a shredding, idempotente) y confirmación de ejecución.
    /// </summary>
    Task<CryptoShreddingResult> ExecuteWithEvidenceAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Indica si el usuario ya fue sometido a Crypto-Shredding (tumba sin PII).</summary>
    Task<bool> IsCryptoShreddedAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Indica si el usuario es el único miembro Active de alguna empresa (bloqueo
    /// legal automático de representante único, Doc 13 §4.2). Consumido por el
    /// verificador compuesto de bloqueos legales del módulo Privacy.
    /// </summary>
    Task<bool> IsSoleActiveRepresentativeAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Resultado del Crypto-Shredding con evidencia técnica sin PII (Doc 13 §4.1).</summary>
public sealed record CryptoShreddingResult(
    bool Executed,

    /// <summary>Claves individuales destruidas (0 si el shredding previo ya las destruyó).</summary>
    int KeysDestroyed);
