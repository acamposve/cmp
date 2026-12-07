namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Base de value objects con igualdad estructural por componentes (Doc 01 §4.1).
/// Las subclases exponen sus componentes de igualdad; dos value objects son iguales
/// si todos sus componentes son iguales y son del mismo tipo.
/// </summary>
public abstract class ValueObject
{
    /// <summary>Componentes que participan en la igualdad estructural y el hash.</summary>
    protected abstract IEnumerable<object?> GetEqualityComponents();

    public override bool Equals(object? obj)
    {
        if (obj is null || obj.GetType() != GetType())
        {
            return false;
        }

        var other = (ValueObject)obj;

        return GetEqualityComponents().SequenceEqual(other.GetEqualityComponents());
    }

    public override int GetHashCode()
    {
        unchecked
        {
            return GetEqualityComponents()
                .Aggregate(17, (hash, component) => (hash * 31) + (component?.GetHashCode() ?? 0));
        }
    }

    public static bool operator ==(ValueObject? left, ValueObject? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(ValueObject? left, ValueObject? right) => !(left == right);
}
