namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Base de entidades con identidad. La igualdad es por tipo + identificador
/// (no por referencia ni por estado), conforme a DDD (Doc 01 §4.1).
/// </summary>
/// <typeparam name="TId">Tipo del identificador (UUID v7 en CMP, constitution §24.1).</typeparam>
public abstract class Entity<TId>
    where TId : notnull
{
    protected Entity(TId id)
    {
        Id = id;
    }

    /// <summary>Identificador único e inmutable de la entidad.</summary>
    public TId Id { get; }

    public override bool Equals(object? obj)
    {
        if (obj is not Entity<TId> other)
        {
            return false;
        }

        if (GetType() != other.GetType())
        {
            return false;
        }

        // Entidades temporales (sin id asignado) se comparan por referencia.
        if (EqualityComparer<TId>.Default.Equals(Id, default!) || EqualityComparer<TId>.Default.Equals(other.Id, default!))
        {
            return ReferenceEquals(this, other);
        }

        return Id.Equals(other.Id);
    }

    public override int GetHashCode() => (GetType().ToString() + Id).GetHashCode();

    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) => !(left == right);
}
