using System.Text.RegularExpressions;

namespace Cmp.Modules.Modules.Domain;

/// <summary>
/// Código de módulo: único dentro de su producto (Doc 06 §2.1 invariante 2).
/// La combinación (product_code, module_code) es globalmente única; la unicidad
/// se garantiza con el índice único <c>ux_modules_product_code</c> (Doc 02 §3.3).
/// </summary>
public sealed partial record ModuleCode
{
    public const int MaxLength = 60;

    public string Value { get; }

    private ModuleCode(string value)
    {
        Value = value;
    }

    /// <summary>Crea el código normalizado (minúsculas, trim); nulo si es inválido.</summary>
    public static ModuleCode? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var normalized = input.Trim().ToLowerInvariant();
        return normalized.Length is < 2 or > MaxLength || !CodePattern().IsMatch(normalized)
            ? null
            : new ModuleCode(normalized);
    }

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex CodePattern();
}
