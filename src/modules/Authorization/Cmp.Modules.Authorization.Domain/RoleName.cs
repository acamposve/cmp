using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Authorization.Domain;

/// <summary>
/// Value Object: nombre de rol único dentro de su ámbito (plataforma o empresa).
/// Doc 05 §2.1: unicidad por (COALESCE(company_id), name) — Doc 02 §3.9bis.
/// </summary>
public sealed class RoleName : ValueObject
{
    public const int MaxLength = 100;

    public string Value { get; }

    private RoleName(string value) => Value = value;

    public static RoleName? Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : new RoleName(trimmed);
    }

    protected override IEnumerable<object> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}
