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

    /// <summary>Indica si el usuario ya fue sometido a Crypto-Shredding (tumba sin PII).</summary>
    Task<bool> IsCryptoShreddedAsync(Guid userId, CancellationToken ct = default);
}
