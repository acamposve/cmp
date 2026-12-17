using System;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Atributo de declaración de capacidad M2M requerida por un endpoint (Doc 09
/// §4.3.1). La clave se compara contra approved_capabilities de la credencial
/// M2M (techo M2M, Doc 09 §2.2). Los endpoints sin el atributo no exigen
/// capacidad. Vive en BuildingBlocks.Application para que cualquier módulo
/// pueda declararlo sin referenciar el host.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequiredCapabilityAttribute(string capabilityKey) : Attribute
{
    public string CapabilityKey { get; } = capabilityKey;
}
