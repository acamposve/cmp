using System.Text.RegularExpressions;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Value Object: clave de permiso en formato canónico
/// <c>&lt;product_code&gt;.&lt;module_code&gt;.&lt;action&gt;</c> (Doc 05 §2.1, invariante 5).
/// Globalmente única en toda la plataforma: el prefijo del producto evita colisiones
/// entre productos en overrides y en cualquier uso del catálogo de permisos.
/// </summary>
public sealed partial class PermissionKey : ValueObject
{
    /// <summary>Producto reservado de plataforma para la administración de la empresa (Doc 05 §3.2).</summary>
    public const string PlatformProductCode = "cmp-platform";

    /// <summary>Formato canónico: producto (kebab-case), módulo (snake_case) y acción (snake_case).</summary>
    private static readonly Regex CanonicalPattern = ProductCodeRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9-]*\.[a-z][a-z0-9-]*\.[a-z][a-z0-9-]*$")]
    private static partial Regex ProductCodeRegex();

    public string Value { get; }

    private PermissionKey(string value) => Value = value;

    /// <summary>
    /// Crea la clave validando el formato canónico. Devuelve null si el formato
    /// no es <c>&lt;product_code&gt;.&lt;module_code&gt;.&lt;action&gt;</c>.
    /// </summary>
    public static PermissionKey? Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !CanonicalPattern.IsMatch(value))
        {
            return null;
        }

        return new PermissionKey(value);
    }

    /// <summary>Código de producto (primer segmento).</summary>
    public string ProductCode => Value.Split('.')[0];

    /// <summary>Código de módulo (segundo segmento).</summary>
    public string ModuleCode => Value.Split('.')[1];

    /// <summary>Acción (tercer segmento).</summary>
    public string Action => Value.Split('.')[2];

    protected override IEnumerable<object> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
