using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Modules.Strategies.Domain;
using Edgemont.Modules.Strategies.Persistence;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Strategies.Application;

/// <summary>
/// Application service implementing <see cref="IStrategiesModule"/>.
/// Orchestrates <see cref="Strategy"/> persistence with its paired double-entry Trading Ledger
/// exclusively through <see cref="ILedgerModule"/> (narrow cross-module contract):
/// <list type="bullet">
///   <item>On creation: persists the Strategy and immediately provisions its Ledger book (rolling back on failure).</item>
///   <item>On reserve change: executes an explicit <c>MoveCashToReserve</c> or <c>ReleaseReserveToCash</c>
///         Ledger transfer first so the Strategy's target reserve never diverges from actual protected cash.</item>
///   <item>On reads: joins persisted Strategy targets with live Ledger balances to compute exact goal progress.</item>
/// </list>
/// </summary>
public sealed class StrategiesModuleService : IStrategiesModule
{
    private readonly IStrategyRepository _repository;
    private readonly ILedgerModule _ledger;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="StrategiesModuleService"/>.
    /// </summary>
    /// <param name="repository">Strategy persistence repository.</param>
    /// <param name="ledger">Cross-module Trading Ledger port.</param>
    /// <param name="clock">Deterministic UTC clock.</param>
    public StrategiesModuleService(IStrategyRepository repository, ILedgerModule ledger, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(clock);
        _repository = repository;
        _ledger = ledger;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Result<StrategyDetailDto>> CreateStrategyAsync(
        CreateStrategyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        DateTimeOffset now = _clock.UtcNow;
        Result<Strategy> created = Strategy.Create(request, now);
        if (created.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(created.Error!);
        }

        Strategy strategy = created.Value;
        Result insert = await _repository.InsertAsync(strategy, cancellationToken).ConfigureAwait(false);
        if (insert.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(insert.Error!);
        }

        Result<StrategyBalancesDto> provisioned = await _ledger.ProvisionBookAsync(
            new ProvisionBookRequest(
                strategy.Id,
                strategy.Currency,
                strategy.StartingBudget,
                strategy.TargetReserve,
                $"Initial funding for {strategy.Name}"),
            cancellationToken).ConfigureAwait(false);

        if (provisioned.IsFailure)
        {
            // Compensate so we never leave an orphaned Strategy without a paired Trading Ledger.
            await _repository.DeleteAsync(strategy.Id, cancellationToken).ConfigureAwait(false);
            return Result<StrategyDetailDto>.Failure(provisioned.Error!);
        }

        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        return Result<StrategyDetailDto>.Success(strategy.ToDetailDto(provisioned.Value, today));
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<StrategySummaryDto>>> ListStrategiesAsync(
        CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<Strategy>> listResult = await _repository.ListAllAsync(cancellationToken).ConfigureAwait(false);
        if (listResult.IsFailure)
        {
            return Result<IReadOnlyList<StrategySummaryDto>>.Failure(listResult.Error!);
        }

        DateOnly today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);
        List<StrategySummaryDto> summaries = new(listResult.Value.Count);

        foreach (Strategy strategy in listResult.Value)
        {
            Result<StrategyBalancesDto> balResult = await _ledger.GetStrategyBalancesAsync(strategy.Id, cancellationToken).ConfigureAwait(false);
            if (balResult.IsFailure)
            {
                return Result<IReadOnlyList<StrategySummaryDto>>.Failure(balResult.Error!);
            }

            summaries.Add(strategy.ToSummaryDto(balResult.Value, today));
        }

        return Result<IReadOnlyList<StrategySummaryDto>>.Success(summaries);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyDetailDto>> GetStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        Result<Strategy> strategyResult = await _repository.GetByIdAsync(strategyId, cancellationToken).ConfigureAwait(false);
        if (strategyResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(strategyResult.Error!);
        }

        Result<StrategyBalancesDto> balResult = await _ledger.GetStrategyBalancesAsync(strategyId, cancellationToken).ConfigureAwait(false);
        if (balResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(balResult.Error!);
        }

        DateOnly today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);
        return Result<StrategyDetailDto>.Success(strategyResult.Value.ToDetailDto(balResult.Value, today));
    }

    /// <inheritdoc />
    public async Task<Result<StrategyDetailDto>> UpdateStrategySettingsAsync(
        UpdateStrategySettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<Strategy> existingResult = await _repository.GetByIdAsync(request.StrategyId, cancellationToken).ConfigureAwait(false);
        if (existingResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(existingResult.Error!);
        }

        Strategy existing = existingResult.Value;
        DateTimeOffset now = _clock.UtcNow;

        Result<Strategy> updatedResult = existing.WithUpdatedSettings(request, now);
        if (updatedResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(updatedResult.Error!);
        }

        Strategy updated = updatedResult.Value;

        // If TargetReserve changed, perform the explicit double-entry Ledger transfer first.
        // If the user tries to raise reserve beyond free Available Cash, the Ledger rejects it
        // before we persist the Strategy settings.
        Result<StrategyBalancesDto> currentBal = await _ledger.GetStrategyBalancesAsync(existing.Id, cancellationToken).ConfigureAwait(false);
        if (currentBal.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(currentBal.Error!);
        }

        long reserveDeltaMinor = checked(updated.TargetReserve.AmountMinor - currentBal.Value.ProtectedReserve.AmountMinor);
        if (reserveDeltaMinor != 0L)
        {
            CapitalTransferKind transferKind = reserveDeltaMinor > 0L
                ? CapitalTransferKind.MoveCashToReserve
                : CapitalTransferKind.ReleaseReserveToCash;
            Money transferAmount = new(Math.Abs(reserveDeltaMinor), updated.Currency);
            string transferDesc = reserveDeltaMinor > 0L
                ? "Protected reserve increased in strategy settings"
                : "Protected reserve reduced in strategy settings";

            Result<TransactionId> transfer = await _ledger.RecordCapitalTransferAsync(
                new CapitalTransferRequest(existing.Id, transferKind, transferAmount, transferDesc),
                cancellationToken).ConfigureAwait(false);

            if (transfer.IsFailure)
            {
                return Result<StrategyDetailDto>.Failure(transfer.Error!);
            }
        }

        Result save = await _repository.UpdateAsync(updated, cancellationToken).ConfigureAwait(false);
        if (save.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(save.Error!);
        }

        Result<StrategyBalancesDto> refreshedBal = await _ledger.GetStrategyBalancesAsync(existing.Id, cancellationToken).ConfigureAwait(false);
        if (refreshedBal.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(refreshedBal.Error!);
        }

        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        return Result<StrategyDetailDto>.Success(updated.ToDetailDto(refreshedBal.Value, today));
    }

    /// <inheritdoc />
    public async Task<Result<StrategyDetailDto>> MarkGoalReachedAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        Result<Strategy> existingResult = await _repository.GetByIdAsync(strategyId, cancellationToken).ConfigureAwait(false);
        if (existingResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(existingResult.Error!);
        }

        Result<StrategyBalancesDto> balResult = await _ledger.GetStrategyBalancesAsync(strategyId, cancellationToken).ConfigureAwait(false);
        if (balResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(balResult.Error!);
        }

        DateTimeOffset now = _clock.UtcNow;
        Result<Strategy> reachedResult = existingResult.Value.WithGoalReached(balResult.Value, now);
        if (reachedResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(reachedResult.Error!);
        }

        Result save = await _repository.UpdateAsync(reachedResult.Value, cancellationToken).ConfigureAwait(false);
        if (save.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(save.Error!);
        }

        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        return Result<StrategyDetailDto>.Success(reachedResult.Value.ToDetailDto(balResult.Value, today));
    }

    /// <inheritdoc />
    public async Task<Result<StrategyDetailDto>> SetStatusAsync(
        ChangeStrategyStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<Strategy> existingResult = await _repository.GetByIdAsync(request.StrategyId, cancellationToken).ConfigureAwait(false);
        if (existingResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(existingResult.Error!);
        }

        DateTimeOffset now = _clock.UtcNow;
        Result<Strategy> updatedResult = existingResult.Value.WithStatus(request.NewStatus, now);
        if (updatedResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(updatedResult.Error!);
        }

        Result save = await _repository.UpdateAsync(updatedResult.Value, cancellationToken).ConfigureAwait(false);
        if (save.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(save.Error!);
        }

        Result<StrategyBalancesDto> balResult = await _ledger.GetStrategyBalancesAsync(request.StrategyId, cancellationToken).ConfigureAwait(false);
        if (balResult.IsFailure)
        {
            return Result<StrategyDetailDto>.Failure(balResult.Error!);
        }

        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        return Result<StrategyDetailDto>.Success(updatedResult.Value.ToDetailDto(balResult.Value, today));
    }
}
