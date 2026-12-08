using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Companies.Domain;

/// <summary>
/// Identificación fiscal de la empresa. Valida formato y normaliza eliminando
/// espacios y guiones (Doc 03 §2.3). La unicidad global NO se valida aquí: se
/// valida en <c>RegisterCompanyCommandHandler</c> (consulta previa) y se garantiza
/// con el índice único <c>ux_companies_tax_identification</c> en PostgreSQL (Doc 02 §3.1).
/// </summary>
public sealed record TaxIdentification
{
    public string Value { get; }

    private TaxIdentification(string value)
    {
        Value = value;
    }

    /// <summary>Crea la identificación fiscal normalizada; nulo si es inválida.</summary>
    public static TaxIdentification? Create(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        // Normalización: sin espacios, guiones ni puntos (Doc 03 §2.3).
        var normalized = input.Trim()
            .Replace(" ", string.Empty)
            .Replace("-", string.Empty)
            .Replace(".", string.Empty);

        return normalized.Length is < 6 or > 20
            ? null
            : new TaxIdentification(normalized);
    }
}
