using System.Text.RegularExpressions;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Products.Domain;

/// <summary>
/// Código comercial único de producto en toda la plataforma (Doc 06 §2.1, invariante 2).
/// Alfanumérico en minúsculas con guiones (p. ej. <c>presencia-web</c>), inmutable.
/// La unicidad global NO se valida aquí: se valida en el handler (consulta previa) y
/// se garantiza con el índice único <c>ux_products_code</c> en PostgreSQL (Doc 02 §3.3).
/// </summary>
public sealed partial record ProductCode
{
    public const int MaxLength = 60;

    public string Value { get; }

    private ProductCode(string value)
    {
        Value = value;
    }

    /// <summary>Crea el código normalizado (minúsculas, trim); nulo si es inválido.</summary>
    public static ProductCode? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var normalized = input.Trim().ToLowerInvariant();
        return normalized.Length is < 3 or > MaxLength || !CodePattern().IsMatch(normalized)
            ? null
            : new ProductCode(normalized);
    }

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex CodePattern();
}
