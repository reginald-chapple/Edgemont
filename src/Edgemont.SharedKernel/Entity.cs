namespace Edgemont.SharedKernel;

/// <summary>
/// Base class for DDD entities whose equality is defined strictly by their strongly typed identity <typeparamref name="TId"/>.
/// </summary>
/// <typeparam name="TId">Strongly typed identifier type.</typeparam>
public abstract class Entity<TId> : IEquatable<Entity<TId>>
    where TId : struct, IEquatable<TId>
{
    /// <summary>
    /// Initializes a new entity with the given strongly typed identifier.
    /// </summary>
    /// <param name="id">Entity identifier.</param>
    protected Entity(TId id)
    {
        Id = id;
    }

    /// <summary>
    /// Gets the entity's immutable identity.
    /// </summary>
    public TId Id { get; }

    /// <inheritdoc />
    public bool Equals(Entity<TId>? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return GetType() == other.GetType() && Id.Equals(other.Id);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Entity<TId> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}

/// <summary>
/// Base class for DDD Aggregate Roots enforcing transactional consistency boundaries.
/// </summary>
/// <typeparam name="TId">Strongly typed aggregate identifier.</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>
    where TId : struct, IEquatable<TId>
{
    /// <summary>
    /// Initializes a new aggregate root with the given strongly typed identifier.
    /// </summary>
    /// <param name="id">Aggregate root identifier.</param>
    protected AggregateRoot(TId id)
        : base(id)
    {
    }
}
