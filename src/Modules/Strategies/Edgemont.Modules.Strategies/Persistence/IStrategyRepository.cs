using Edgemont.Modules.Strategies.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Strategies.Persistence;

/// <summary>
/// Persistence port for the Multi-Category Strategy Hub bounded context.
/// Implemented by <see cref="InMemoryStrategyRepository"/> and <see cref="PostgresStrategyRepository"/>
/// (mapped to <c>0003_strategies.sql</c>).
/// </summary>
public interface IStrategyRepository
{
    /// <summary>Persists a newly created Strategy and its normalized multi-category scope atomically.</summary>
    Task<Result> InsertAsync(Strategy strategy, CancellationToken cancellationToken = default);

    /// <summary>Retrieves a single Strategy by identifier, or returns a NotFound domain error.</summary>
    Task<Result<Strategy>> GetByIdAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>Lists all Strategies ordered by status priority, nearest target date, and newest first.</summary>
    Task<Result<IReadOnlyList<Strategy>>> ListAllAsync(CancellationToken cancellationToken = default);

    /// <summary>Atomically updates a Strategy's mutable settings and replaces its normalized category set.</summary>
    Task<Result> UpdateAsync(Strategy strategy, CancellationToken cancellationToken = default);

    /// <summary>Deletes a Strategy row (used strictly for compensating rollback if initial Ledger provisioning fails).</summary>
    Task<Result> DeleteAsync(StrategyId strategyId, CancellationToken cancellationToken = default);
}
