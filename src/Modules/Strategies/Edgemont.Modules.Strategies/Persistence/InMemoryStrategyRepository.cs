using System.Collections.Concurrent;
using Edgemont.Modules.Strategies.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Strategies.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="IStrategyRepository"/> for fast unit tests, HTTP integration tests,
/// and zero-config local workspace runs.
/// </summary>
public sealed class InMemoryStrategyRepository : IStrategyRepository
{
    private readonly ConcurrentDictionary<StrategyId, Strategy> _strategies = new();

    /// <inheritdoc />
    public Task<Result> InsertAsync(Strategy strategy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_strategies.TryAdd(strategy.Id, strategy))
        {
            return Task.FromResult(Result.Failure(
                DomainError.Conflict("strategy.already_exists", "A strategy with this identifier already exists.")));
        }

        return Task.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public Task<Result<Strategy>> GetByIdAsync(StrategyId strategyId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_strategies.TryGetValue(strategyId, out Strategy? strategy))
        {
            return Task.FromResult(Result<Strategy>.Failure(
                DomainError.NotFound("strategy.not_found", "Strategy was not found.")));
        }

        return Task.FromResult(Result<Strategy>.Success(strategy));
    }

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<Strategy>>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Strategy[] ordered = _strategies.Values
            .OrderBy(s => (int)s.Status)
            .ThenBy(s => s.TargetDate)
            .ThenByDescending(s => s.CreatedAt)
            .ToArray();

        return Task.FromResult(Result<IReadOnlyList<Strategy>>.Success(ordered));
    }

    /// <inheritdoc />
    public Task<Result> UpdateAsync(Strategy strategy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_strategies.ContainsKey(strategy.Id))
        {
            return Task.FromResult(Result.Failure(
                DomainError.NotFound("strategy.not_found", "Strategy was not found.")));
        }

        _strategies[strategy.Id] = strategy;
        return Task.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public Task<Result> DeleteAsync(StrategyId strategyId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _strategies.TryRemove(strategyId, out _);
        return Task.FromResult(Result.Success());
    }
}
