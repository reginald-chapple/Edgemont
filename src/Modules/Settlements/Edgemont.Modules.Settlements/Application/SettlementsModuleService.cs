using System.Collections.Concurrent;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Settlements.Domain;
using Edgemont.Modules.Settlements.Persistence;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Settlements.Application;

/// <summary>
/// Application orchestrator for Early Sales, Idempotent Event-Deadline Settlements,
/// Forecast Track Record scoring, and Closed-Loop Strategy Goal Reached transitions.
/// Serializes per-lot mutations via keyed semaphores (paired with PostgreSQL row locks)
/// to guarantee zero double-crediting under concurrent refreshes or sale/settlement interleavings.
/// </summary>
public sealed class SettlementsModuleService : ISettlementsModule
{
    private readonly IStrategiesModule _strategies;
    private readonly ILedgerModule _ledger;
    private readonly IPlaybooksModule _playbooks;
    private readonly ForecastAccuracyScorer _scorer;
    private readonly ISettlementRepository _repository;
    private readonly IClock _clock;
    private readonly ConcurrentDictionary<LotId, SemaphoreSlim> _lotLocks = new();

    /// <summary>Initializes a new instance of <see cref="SettlementsModuleService"/>.</summary>
    public SettlementsModuleService(
        IStrategiesModule strategies,
        ILedgerModule ledger,
        IPlaybooksModule playbooks,
        ForecastAccuracyScorer scorer,
        ISettlementRepository repository,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(playbooks);
        ArgumentNullException.ThrowIfNull(scorer);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);

        _strategies = strategies;
        _ledger = ledger;
        _playbooks = playbooks;
        _scorer = scorer;
        _repository = repository;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Result<RecordEarlySaleResultDto>> RecordEarlySaleAsync(
        RecordEarlySaleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ContractsSold <= 0)
        {
            return Result<RecordEarlySaleResultDto>.Failure(
                DomainError.Validation("settlements.invalid_sale_qty", "Contracts sold must be at least 1."));
        }

        if (request.SalePricePerContract.AmountMinor < 0 || request.Fee.AmountMinor < 0)
        {
            return Result<RecordEarlySaleResultDto>.Failure(
                DomainError.Validation("settlements.negative_sale_amount", "Sale price and fee cannot be negative."));
        }

        SemaphoreSlim lotGate = _lotLocks.GetOrAdd(request.LotId, _ => new SemaphoreSlim(1, 1));
        await lotGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Money grossProceeds = new(
                checked(request.ContractsSold * request.SalePricePerContract.AmountMinor),
                request.SalePricePerContract.Currency);

            string desc = string.IsNullOrWhiteSpace(request.Description)
                ? $"Early sale of {request.ContractsSold} contract(s) at {request.SalePricePerContract.FormatPlain()}"
                : request.Description.Trim();

            Result<PositionLotDto> saleRes = await _ledger.RecordTradeSaleAsync(
                new RecordTradeSaleRequest(
                    StrategyId: request.StrategyId,
                    LotId: request.LotId,
                    ContractsSold: request.ContractsSold,
                    GrossProceeds: grossProceeds,
                    Fee: request.Fee,
                    Description: desc),
                cancellationToken).ConfigureAwait(false);

            if (saleRes.IsFailure)
            {
                return Result<RecordEarlySaleResultDto>.Failure(saleRes.Error!);
            }

            (StrategyBalancesDto balances, bool goalReached) =
                await EvaluateClosedLoopGoalReachedAsync(request.StrategyId, cancellationToken).ConfigureAwait(false);

            return Result<RecordEarlySaleResultDto>.Success(
                new RecordEarlySaleResultDto(saleRes.Value, balances, goalReached));
        }
        finally
        {
            lotGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<SettlementEventDto>> StageDeadlineSettlementAsync(
        StageDeadlineSettlementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        SemaphoreSlim lotGate = _lotLocks.GetOrAdd(request.LotId, _ => new SemaphoreSlim(1, 1));
        await lotGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string outcomeSlug = request.ResolvedOutcome == PositionSide.Yes ? "yes" : "no";
            string settlementKey = string.IsNullOrWhiteSpace(request.SettlementEventKey)
                ? $"deadline:{request.LotId}:{outcomeSlug}"
                : request.SettlementEventKey.Trim();

            // Strict idempotency: if this (lot_id, settlement_event_key) already exists, return it untouched
            SettlementEventDto? existing = await _repository
                .GetByLotAndKeyAsync(request.LotId, settlementKey, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return Result<SettlementEventDto>.Success(existing);
            }

            Result<IReadOnlyList<PositionLotDto>> lotsRes = await _ledger
                .GetPositionLotsAsync(request.StrategyId, cancellationToken)
                .ConfigureAwait(false);
            if (lotsRes.IsFailure)
            {
                return Result<SettlementEventDto>.Failure(lotsRes.Error!);
            }

            PositionLotDto? lot = lotsRes.Value.FirstOrDefault(l => l.LotId == request.LotId);
            if (lot is null)
            {
                return Result<SettlementEventDto>.Failure(
                    DomainError.NotFound("settlements.lot_not_found", "Position lot was not found."));
            }

            if (lot.Status == LotStatus.Closed || lot.ContractsRemaining <= 0)
            {
                return Result<SettlementEventDto>.Failure(
                    DomainError.Conflict("settlements.lot_closed", "This position lot is already closed."));
            }

            Currency currency = lot.UnitCost.Currency;
            Money fee = request.SettlementFee ?? Money.Zero(currency);
            if (fee.AmountMinor < 0)
            {
                return Result<SettlementEventDto>.Failure(
                    DomainError.Validation("settlements.negative_fee", "Settlement fee cannot be negative."));
            }

            long payoutPerContractMinor = lot.Side == request.ResolvedOutcome ? 100L : 0L;
            Money payoutPerContract = new(payoutPerContractMinor, currency);
            Money grossPayout = new(checked(lot.ContractsRemaining * payoutPerContractMinor), currency);

            string outcomeLabel = request.ResolvedOutcome == PositionSide.Yes ? "YES" : "NO";
            Result<PositionLotDto> stagedLotRes = await _ledger.StageSettlementAsync(
                new StageSettlementRequest(
                    StrategyId: request.StrategyId,
                    LotId: lot.LotId,
                    SettlementKey: settlementKey,
                    GrossPayout: grossPayout,
                    Fee: fee,
                    Description: $"Deadline settlement ({outcomeLabel}) for {lot.ContractsRemaining} {lot.OptionTicker} contract(s)"),
                cancellationToken).ConfigureAwait(false);

            if (stagedLotRes.IsFailure)
            {
                return Result<SettlementEventDto>.Failure(stagedLotRes.Error!);
            }

            TransactionId stagedTxId = stagedLotRes.Value.StagedSettlementTransactionId
                ?? stagedLotRes.Value.OpenedTransactionId;

            SettlementEventDto record = new(
                SettlementEventId: Guid.CreateVersion7(),
                StrategyId: request.StrategyId,
                LotId: lot.LotId,
                MarketEventId: lot.MarketEventId,
                SettlementEventKey: settlementKey,
                LedgerTransactionId: stagedTxId,
                ResolvedOutcome: request.ResolvedOutcome,
                PayoutPerContract: payoutPerContract,
                SettlementFee: fee,
                Status: SettlementStatus.Staged,
                CreatedAt: _clock.UtcNow,
                ConfirmedAt: null);

            SettlementEventDto persisted = await _repository
                .UpsertStagedSettlementAsync(record, cancellationToken)
                .ConfigureAwait(false);

            return Result<SettlementEventDto>.Success(persisted);
        }
        finally
        {
            lotGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<ConfirmDeadlineSettlementResultDto>> ConfirmDeadlineSettlementAsync(
        StrategyId strategyId,
        LotId lotId,
        CancellationToken cancellationToken = default)
    {
        SemaphoreSlim lotGate = _lotLocks.GetOrAdd(lotId, _ => new SemaphoreSlim(1, 1));
        await lotGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SettlementEventDto? settlement = await _repository
                .GetByLotIdAsync(lotId, cancellationToken)
                .ConfigureAwait(false);
            if (settlement is null || settlement.StrategyId != strategyId)
            {
                return Result<ConfirmDeadlineSettlementResultDto>.Failure(
                    DomainError.NotFound("settlements.not_staged", "No staged deadline settlement was found for this position."));
            }

            // Idempotent return if already confirmed (prevents double-crediting on concurrent or duplicate clicks)
            if (settlement.Status == SettlementStatus.Confirmed)
            {
                Result<IReadOnlyList<PositionLotDto>> existingLotsRes = await _ledger
                    .GetPositionLotsAsync(strategyId, cancellationToken)
                    .ConfigureAwait(false);
                PositionLotDto? closedLot = existingLotsRes.IsSuccess
                    ? existingLotsRes.Value.FirstOrDefault(l => l.LotId == lotId)
                    : null;

                (StrategyBalancesDto currentBalances, bool alreadyGoalReached) =
                    await EvaluateClosedLoopGoalReachedAsync(strategyId, cancellationToken).ConfigureAwait(false);

                return closedLot is not null
                    ? Result<ConfirmDeadlineSettlementResultDto>.Success(
                        new ConfirmDeadlineSettlementResultDto(settlement, closedLot, currentBalances, null, alreadyGoalReached))
                    : Result<ConfirmDeadlineSettlementResultDto>.Failure(
                        DomainError.NotFound("settlements.lot_not_found", "Settled position lot was not found."));
            }

            Result<PositionLotDto> confirmLotRes = await _ledger.ConfirmSettlementAsync(
                new ConfirmSettlementRequest(strategyId, lotId),
                cancellationToken).ConfigureAwait(false);
            if (confirmLotRes.IsFailure)
            {
                return Result<ConfirmDeadlineSettlementResultDto>.Failure(confirmLotRes.Error!);
            }

            DateTimeOffset now = _clock.UtcNow;
            SettlementEventDto confirmedSettlement = await _repository
                .MarkConfirmedAsync(settlement.SettlementEventId, now, cancellationToken)
                .ConfigureAwait(false);

            // Score associated Playbook forecast accuracy (0..100) for Track Record
            ForecastAccuracyScoreDto? accuracyScore = null;
            Result<IReadOnlyList<PlaybookForecastDto>> forecastsRes = await _playbooks
                .ListForecastsForStrategyAsync(strategyId, cancellationToken)
                .ConfigureAwait(false);

            if (forecastsRes.IsSuccess)
            {
                PlaybookForecastDto? matchedForecast = forecastsRes.Value.FirstOrDefault(
                    f => f.ConfirmedLotId == lotId)
                    ?? forecastsRes.Value.FirstOrDefault(f => f.MarketEventId == settlement.MarketEventId);

                if (matchedForecast is not null)
                {
                    ForecastAccuracyScoreDto computed = _scorer.ScoreForecast(
                        matchedForecast,
                        confirmLotRes.Value.OptionTicker,
                        settlement.ResolvedOutcome,
                        now);
                    accuracyScore = await _repository
                        .UpsertAccuracyScoreAsync(computed, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            (StrategyBalancesDto updatedBalances, bool goalReached) =
                await EvaluateClosedLoopGoalReachedAsync(strategyId, cancellationToken).ConfigureAwait(false);

            return Result<ConfirmDeadlineSettlementResultDto>.Success(new ConfirmDeadlineSettlementResultDto(
                Settlement: confirmedSettlement,
                ClosedLot: confirmLotRes.Value,
                UpdatedBalances: updatedBalances,
                AccuracyScore: accuracyScore,
                StrategyGoalReached: goalReached));
        }
        finally
        {
            lotGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<SettlementEventDto>>> ListSettlementsForStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SettlementEventDto> list = await _repository
            .ListSettlementsByStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<SettlementEventDto>>.Success(list);
    }

    /// <inheritdoc />
    public async Task<Result<TrackRecordSummaryDto>> GetTrackRecordAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ForecastAccuracyScoreDto> scores = await _repository
            .ListAccuracyScoresByStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);

        if (scores.Count == 0)
        {
            return Result<TrackRecordSummaryDto>.Success(
                new TrackRecordSummaryDto(strategyId, 0, 0.0, null, 0, []));
        }

        double avgAccuracy = Math.Round(scores.Average(s => s.AccuracyScore), 1);
        List<double> marketScores = scores
            .Where(s => s.MarketAccuracyScore.HasValue)
            .Select(s => s.MarketAccuracyScore!.Value)
            .ToList();
        double? avgMarket = marketScores.Count > 0 ? Math.Round(marketScores.Average(), 1) : null;
        int beatCount = scores.Count(s => s.BeatMarket == true);

        return Result<TrackRecordSummaryDto>.Success(new TrackRecordSummaryDto(
            StrategyId: strategyId,
            TotalScoredForecasts: scores.Count,
            AverageAccuracyScore: avgAccuracy,
            AverageMarketAccuracyScore: avgMarket,
            BeatMarketCount: beatCount,
            Scores: scores));
    }

    private async Task<(StrategyBalancesDto Balances, bool GoalReached)> EvaluateClosedLoopGoalReachedAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken)
    {
        Result<StrategyBalancesDto> balRes = await _ledger
            .GetStrategyBalancesAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        StrategyBalancesDto balances = balRes.Value;

        Result<StrategyDetailDto> stratRes = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);

        bool goalReached = false;
        if (stratRes.IsSuccess)
        {
            StrategyDetailDto strategy = stratRes.Value;
            if (strategy.Status == StrategyStatus.GoalReached)
            {
                goalReached = true;
            }
            else if (strategy.Status == StrategyStatus.Active &&
                     balances.TotalEquity.AmountMinor >= strategy.FinancialGoal.AmountMinor)
            {
                Result<StrategyDetailDto> markRes = await _strategies
                    .MarkGoalReachedAsync(strategyId, cancellationToken)
                    .ConfigureAwait(false);
                goalReached = markRes.IsSuccess;
            }
        }

        return (balances, goalReached);
    }
}
