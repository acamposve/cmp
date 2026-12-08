using Cmp.Modules.Authorization.Domain;

namespace Cmp.Modules.Authorization.Application;

/// <summary>
/// Puerto desacoplado para obtener las capacidades contratadas y activas de una
/// empresa/producto (techo del plan, Doc 05 §2.2 invariante 3). Consumirá
/// Subscriptions/Products cuando se implementen en Wave 2; hasta entonces,
/// Infrastructure provee un adaptador inicial.
/// </summary>
public interface IContractedCapabilitiesProvider
{
    /// <summary>
    /// Devuelve las claves de permiso contratadas y activas para la empresa y
    /// producto indicados. Conjunto vacío si el producto no está contratado o
    /// la suscripción no está activa.
    /// </summary>
    Task<IReadOnlySet<PermissionKey>> GetContractedCapabilitiesAsync(
        Guid companyId, Guid productId, CancellationToken ct = default);
}
