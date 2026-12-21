using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Playbooks.Domain;
using Edgemont.Modules.Playbooks.Persistence;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Application;

/// <summary>
/// Application orchestrator for Guided Event Playbooks &amp; Envelope-Bounded Option Sizing.
/// Coordinates sibling module <c>*.Contracts</c> ports (<see cref="IStrategiesModule"/>,
/// <see cref="IPlanningModule"/>, <see cref="IMarketEventsModule"/>, and <see cref="ILedgerModule"/>)
/// without ever referencing sibling implementation assemblies.
/// </summary>
public sealed class PlaybooksModuleService : IPlaybooksModule
{
    private readonly IStrategiesModule _strategies;
    private readonly IPlanningModule _planning;
    private readonly IMarketEventsModule _marketEvents;
    private readonly ILedgerModule _ledger;
    private readonly PlaybookCalculationEngine _calculator;
    private readonly EnvelopeOptionSizer _sizer;
    private readonly IPlaybookForecastRepository _repository;
    private readonly IClock _clock;

    /// <summary>Initializes a new instance of <see cref="PlaybooksModuleService"/>.</summary>
    public PlaybooksModuleService(
        IStrategiesModule strategies,
        IPlanningModule planning,
        IMarketEventsModule marketEvents,
        ILedgerModule ledger,
        PlaybookCalculationEngine calculator,
        EnvelopeOptionSizer sizer,
        IPlaybookForecastRepository repository,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(planning);
        ArgumentNullException.ThrowIfNull(marketEvents);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(calculator);
        ArgumentNullException.ThrowIfNull(sizer);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);

        _strategies = strategies;
        _planning = planning;
        _marketEvents = marketEvents;
        _ledger = ledger;
        _calculator = calculator;
        _sizer = sizer;
        _repository = repository;
        _clock = clock;
    }

    /// <inheritdoc />
    public PlaybookSpecificationDto GetSpecification(ArchetypeSlug archetype) => PlaybookCatalog.Get(archetype);

    /// <inheritdoc />
    public IReadOnlyList<PlaybookSpecificationDto> ListAllSpecifications() => PlaybookCatalog.ListAll();

    /// <inheritdoc />
    public async Task<Result<PlaybookForecastDto>> RunPlaybookAsync(
        RunPlaybookRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<(StrategyDetailDto Strategy, StrategyPlanDto ActivePlan, PlanPickDto Pick, MarketEventDto Event)> ctxRes =
            await LoadActivePickContextAsync(request.StrategyId, request.PlanPickId, cancellationToken).ConfigureAwait(false);
        if (ctxRes.IsFailure)
        {
            return Result<PlaybookForecastDto>.Failure(ctxRes.Error!);
        }

        (StrategyDetailDto strategy, StrategyPlanDto activePlan, PlanPickDto pick, MarketEventDto marketEvent) = ctxRes.Value;

        PlaybookForecastDto? existing = await _repository.GetByPickIdAsync(pick.PickId, cancellationToken).ConfigureAwait(false);
        if (existing is not null && existing.Status == PlaybookForecastStatus.Confirmed)
        {
            return Result<PlaybookForecastDto>.Failure(
                DomainError.Conflict("playbooks.already_confirmed", "This pick's trade has already been confirmed and cannot be recalculated."));
        }

        ArchetypeSlug archetype = marketEvent.EffectiveArchetype;
        IReadOnlyDictionary<string, double> normalizedInputs = PlaybookCatalog.NormalizeInputs(archetype, request.Inputs);
        Money effectiveEnvelope = EnvelopeOptionSizer.ComputeEffectiveEnvelope(
            pick.RemainingEnvelope,
            strategy.Balances.AvailableCash,
            strategy.MaxPerEvent);

        Result<(IReadOnlyList<PlaybookOptionAnalysisDto> Options, bool MarginAdjusted, double ConfidenceFactor)> analysisRes =
            await Task.Run(
                () => _calculator.AnalyzeEvent(marketEvent, archetype, normalizedInputs, strategy.Currency),
                cancellationToken).ConfigureAwait(false);

        if (analysisRes.IsFailure)
        {
            return Result<PlaybookForecastDto>.Failure(analysisRes.Error!);
        }

        (IReadOnlyList<PlaybookOptionAnalysisDto> options, bool marginAdjusted, double confidenceFactor) = analysisRes.Value;

        // Fetch on-demand order-book snapshots for top positive-edge tickers to check VWAP slippage
        Dictionary<string, OrderBookSnapshotDto> orderBooks = new(StringComparer.OrdinalIgnoreCase);
        if (request.FetchOrderBookForSlippage)
        {
            foreach (PlaybookOptionAnalysisDto opt in options.OrderByDescending(o => Math.Abs(o.EdgePoints)).Take(2))
            {
                Result<OrderBookSnapshotDto> bookRes = await _marketEvents
                    .FetchOrderBookAsync(marketEvent.Venue, opt.MarketTicker, cancellationToken)
                    .ConfigureAwait(false);
                if (bookRes.IsSuccess)
                {
                    orderBooks[opt.MarketTicker] = bookRes.Value;
                }
            }
        }

        (PlaybookAction action, IReadOnlyList<TradeRecommendationDto> recommendations, string summary) =
            await Task.Run(
                () => _sizer.SizeRecommendations(
                    marketEvent,
                    options,
                    effectiveEnvelope,
                    strategy.RiskPosture,
                    confidenceFactor,
                    orderBooks),
                cancellationToken).ConfigureAwait(false);

        TradeRecommendationDto? primary = recommendations.Count > 0 ? recommendations[0] : null;
        Money zero = Money.Zero(strategy.Currency);
        DateTimeOffset now = _clock.UtcNow;

        PlaybookForecastDto forecast = new(
            ForecastId: existing?.ForecastId ?? ForecastId.New(),
            StrategyId: strategy.StrategyId,
            PlanId: activePlan.PlanId,
            PlanPickId: pick.PickId,
            MarketEventId: marketEvent.Id,
            ArchetypeSlug: archetype,
            Currency: strategy.Currency,
            Inputs: normalizedInputs,
            Options: options,
            Recommendations: recommendations,
            MarginAdjusted: marginAdjusted,
            SummaryText: summary,
            RecommendedAction: action,
            EffectiveEnvelope: effectiveEnvelope,
            RecommendedTicker: primary?.MarketTicker,
            RecommendedSide: primary?.Side,
            RecommendedContracts: primary?.Contracts ?? 0,
            RecommendedUnitCost: primary?.UnitCost ?? zero,
            RecommendedFee: primary?.EstimatedFee ?? zero,
            RecommendedTotalCost: primary?.TotalCost ?? zero,
            ConfirmedLotId: null,
            ConfirmedTransactionId: null,
            Status: PlaybookForecastStatus.Draft,
            CreatedAt: existing?.CreatedAt ?? now,
            UpdatedAt: now);

        PlaybookForecastDto saved = await _repository.UpsertAsync(forecast, cancellationToken).ConfigureAwait(false);
        return Result<PlaybookForecastDto>.Success(saved);
    }

    /// <inheritdoc />
    public async Task<Result<PlaybookForecastDto?>> GetForecastForPickAsync(
        PlanPickId planPickId,
        CancellationToken cancellationToken = default)
    {
        PlaybookForecastDto? found = await _repository.GetByPickIdAsync(planPickId, cancellationToken).ConfigureAwait(false);
        return Result<PlaybookForecastDto?>.Success(found);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<PlaybookForecastDto>>> ListForecastsForStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PlaybookForecastDto> list = await _repository
            .ListByStrategyIdAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<PlaybookForecastDto>>.Success(list);
    }

    /// <inheritdoc />
    public async Task<Result<ConfirmPlaybookTradeResultDto>> ConfirmTradeAsync(
        ConfirmPlaybookTradeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<(StrategyDetailDto Strategy, StrategyPlanDto ActivePlan, PlanPickDto Pick, MarketEventDto Event)> ctxRes =
            await LoadActivePickContextAsync(request.StrategyId, request.PlanPickId, cancellationToken).ConfigureAwait(false);
        if (ctxRes.IsFailure)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(ctxRes.Error!);
        }

        (StrategyDetailDto strategy, StrategyPlanDto activePlan, PlanPickDto pick, MarketEventDto marketEvent) = ctxRes.Value;

        if (strategy.Status != StrategyStatus.Active)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Conflict("playbooks.strategy_not_active", "Only active Strategies can confirm new trades."));
        }

        if (pick.Status != PlanPickStatus.PendingPlaybook)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Conflict("playbooks.pick_not_pending", "This pick is no longer open for a new trade."));
        }

        PlaybookForecastDto? forecast = await _repository.GetByPickIdAsync(pick.PickId, cancellationToken).ConfigureAwait(false);
        if (forecast is null)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Validation("playbooks.forecast_required", "Run the Guided Playbook first before confirming a trade."));
        }

        if (forecast.Status != PlaybookForecastStatus.Draft)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Conflict("playbooks.forecast_closed", "This Playbook forecast has already been finalized."));
        }

        string? ticker = !string.IsNullOrWhiteSpace(request.OverrideTicker)
            ? request.OverrideTicker.Trim()
            : forecast.RecommendedTicker;
        PositionSide? side = request.OverrideSide ?? forecast.RecommendedSide;
        int requestedContracts = request.OverrideContracts ?? forecast.RecommendedContracts;

        if (string.IsNullOrWhiteSpace(ticker) || !side.HasValue)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Validation("playbooks.no_trade_selected", "No tradable option is selected to confirm."));
        }

        if (requestedContracts <= 0)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Validation("playbooks.invalid_contracts", "Contract quantity must be at least 1."));
        }

        ChildMarketDto? child = marketEvent.ChildMarkets.FirstOrDefault(
            m => string.Equals(m.MarketTicker, ticker, StringComparison.OrdinalIgnoreCase));
        if (child is null)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.NotFound("playbooks.ticker_not_found", "Selected contract was not found on this market event."));
        }

        // Strict business-logic envelope cap: min(pick_remaining_envelope, available_cash, max_per_event)
        Money liveEffectiveEnvelope = EnvelopeOptionSizer.ComputeEffectiveEnvelope(
            pick.RemainingEnvelope,
            strategy.Balances.AvailableCash,
            strategy.MaxPerEvent);

        // Compute exact all-in cost for requested contracts without silent truncation so over-envelope attempts fail explicitly
        ushort askBps = side.Value == PositionSide.Yes
            ? child.YesAskBps
            : (child.NoAskBps > 0 ? child.NoAskBps : (ushort)Math.Clamp(10_000 - child.YesBidBps, 1, 9_999));
        if (askBps == 0 || askBps >= 10_000)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Validation("playbooks.unquoted_contract", "Selected contract does not have a live tradable price."));
        }

        (FeeScheduleKind feeKind, double feeRate) = PlaybookCalculationEngine.ResolveFeeSchedule(marketEvent.Venue, child);
        long unitCostMinor = Math.Max(1L, (long)Math.Ceiling(askBps / 100.0));
        long feePerContractMinor = PlaybookCalculationEngine.EstimateEntryFeeCents(askBps / 10_000.0, feeKind, feeRate);
        long totalFeeMinor = checked(feePerContractMinor * requestedContracts);
        long totalCostMinor = checked((unitCostMinor * requestedContracts) + totalFeeMinor);

        if (totalCostMinor > liveEffectiveEnvelope.AmountMinor)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(
                DomainError.Validation(
                    "playbooks.envelope_exceeded",
                    $"Order all-in cost ({new Money(totalCostMinor, strategy.Currency).FormatPlain()}) exceeds your allowed budget envelope ({liveEffectiveEnvelope.FormatPlain()})."));
        }

        Money unitCost = new(unitCostMinor, strategy.Currency);
        Money fee = new(totalFeeMinor, strategy.Currency);
        Money totalCost = new(totalCostMinor, strategy.Currency);

        string sideLabel = side.Value == PositionSide.Yes ? "YES" : "NO";
        string description = $"Open {requestedContracts} {sideLabel} on {child.MarketTicker} ({marketEvent.Title})";

        Result<PositionLotDto> lotRes = await _ledger.RecordTradeOpenAsync(
            new RecordTradeOpenRequest(
                StrategyId: strategy.StrategyId,
                MarketEventId: marketEvent.Id,
                OptionTicker: child.MarketTicker,
                Side: side.Value,
                Contracts: requestedContracts,
                UnitCost: unitCost,
                Fee: fee,
                Description: description),
            cancellationToken).ConfigureAwait(false);

        if (lotRes.IsFailure)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(lotRes.Error!);
        }

        Result<PlanPickDto> enteredRes = await _planning
            .MarkPickEnteredAsync(pick.PickId, totalCost, cancellationToken)
            .ConfigureAwait(false);

        if (enteredRes.IsFailure)
        {
            return Result<ConfirmPlaybookTradeResultDto>.Failure(enteredRes.Error!);
        }

        PlaybookForecastDto confirmedForecast = forecast with
        {
            EffectiveEnvelope = liveEffectiveEnvelope,
            RecommendedTicker = child.MarketTicker,
            RecommendedSide = side.Value,
            RecommendedContracts = requestedContracts,
            RecommendedUnitCost = unitCost,
            RecommendedFee = fee,
            RecommendedTotalCost = totalCost,
            ConfirmedLotId = lotRes.Value.LotId,
            ConfirmedTransactionId = lotRes.Value.OpenedTransactionId,
            Status = PlaybookForecastStatus.Confirmed,
            UpdatedAt = _clock.UtcNow,
        };

        PlaybookForecastDto persisted = await _repository.UpsertAsync(confirmedForecast, cancellationToken).ConfigureAwait(false);

        return Result<ConfirmPlaybookTradeResultDto>.Success(new ConfirmPlaybookTradeResultDto(
            Forecast: persisted,
            LotId: lotRes.Value.LotId,
            TransactionId: lotRes.Value.OpenedTransactionId,
            TotalCost: totalCost,
            RemainingEnvelope: enteredRes.Value.RemainingEnvelope));
    }

    /// <inheritdoc />
    public async Task<Result<PlaybookForecastDto>> SkipAndRebalanceAsync(
        StrategyId strategyId,
        PlanPickId planPickId,
        CancellationToken cancellationToken = default)
    {
        Result<(StrategyDetailDto Strategy, StrategyPlanDto ActivePlan, PlanPickDto Pick, MarketEventDto Event)> ctxRes =
            await LoadActivePickContextAsync(strategyId, planPickId, cancellationToken).ConfigureAwait(false);
        if (ctxRes.IsFailure)
        {
            return Result<PlaybookForecastDto>.Failure(ctxRes.Error!);
        }

        (StrategyDetailDto strategy, StrategyPlanDto activePlan, PlanPickDto pick, MarketEventDto marketEvent) = ctxRes.Value;

        if (pick.Status != PlanPickStatus.PendingPlaybook)
        {
            return Result<PlaybookForecastDto>.Failure(
                DomainError.Conflict("playbooks.pick_not_pending", "Only pending picks can be skipped."));
        }

        Result<StrategyPlanDto> releaseRes = await _planning
            .ReleaseSkippedPickAsync(pick.PickId, cancellationToken)
            .ConfigureAwait(false);
        if (releaseRes.IsFailure)
        {
            return Result<PlaybookForecastDto>.Failure(releaseRes.Error!);
        }

        PlaybookForecastDto? existing = await _repository.GetByPickIdAsync(pick.PickId, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = _clock.UtcNow;
        Money zero = Money.Zero(strategy.Currency);

        PlaybookForecastDto skippedForecast = existing is not null
            ? existing with
            {
                RecommendedAction = PlaybookAction.Skip,
                RecommendedTicker = null,
                RecommendedSide = null,
                RecommendedContracts = 0,
                RecommendedUnitCost = zero,
                RecommendedFee = zero,
                RecommendedTotalCost = zero,
                Status = PlaybookForecastStatus.Skipped,
                SummaryText = "Skipped this event and released its budget envelope back to your Goal Plan.",
                UpdatedAt = now,
            }
            : new PlaybookForecastDto(
                ForecastId: ForecastId.New(),
                StrategyId: strategy.StrategyId,
                PlanId: activePlan.PlanId,
                PlanPickId: pick.PickId,
                MarketEventId: marketEvent.Id,
                ArchetypeSlug: marketEvent.EffectiveArchetype,
                Currency: strategy.Currency,
                Inputs: PlaybookCatalog.NormalizeInputs(marketEvent.EffectiveArchetype, null),
                Options: [],
                Recommendations: [],
                MarginAdjusted: false,
                SummaryText: "Skipped this event and released its budget envelope back to your Goal Plan.",
                RecommendedAction: PlaybookAction.Skip,
                EffectiveEnvelope: zero,
                RecommendedTicker: null,
                RecommendedSide: null,
                RecommendedContracts: 0,
                RecommendedUnitCost: zero,
                RecommendedFee: zero,
                RecommendedTotalCost: zero,
                ConfirmedLotId: null,
                ConfirmedTransactionId: null,
                Status: PlaybookForecastStatus.Skipped,
                CreatedAt: now,
                UpdatedAt: now);

        PlaybookForecastDto saved = await _repository.UpsertAsync(skippedForecast, cancellationToken).ConfigureAwait(false);
        return Result<PlaybookForecastDto>.Success(saved);
    }

    private async Task<Result<(StrategyDetailDto Strategy, StrategyPlanDto ActivePlan, PlanPickDto Pick, MarketEventDto Event)>>
        LoadActivePickContextAsync(StrategyId strategyId, PlanPickId pickId, CancellationToken cancellationToken)
    {
        Result<StrategyDetailDto> stratRes = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (stratRes.IsFailure)
        {
            return Result<(StrategyDetailDto, StrategyPlanDto, PlanPickDto, MarketEventDto)>.Failure(stratRes.Error!);
        }

        Result<StrategyPlanDto?> activePlanRes = await _planning
            .GetActivePlanAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (activePlanRes.IsFailure)
        {
            return Result<(StrategyDetailDto, StrategyPlanDto, PlanPickDto, MarketEventDto)>.Failure(activePlanRes.Error!);
        }

        if (activePlanRes.Value is null || activePlanRes.Value.Status != PlanStatus.Active)
        {
            return Result<(StrategyDetailDto, StrategyPlanDto, PlanPickDto, MarketEventDto)>.Failure(
                DomainError.Conflict("playbooks.no_active_plan", "Approve a Goal Plan before opening a Guided Playbook."));
        }

        PlanPickDto? pick = activePlanRes.Value.Picks.FirstOrDefault(p => p.PickId == pickId);
        if (pick is null)
        {
            return Result<(StrategyDetailDto, StrategyPlanDto, PlanPickDto, MarketEventDto)>.Failure(
                DomainError.NotFound("playbooks.pick_not_found", "That pick was not found in the active Goal Plan."));
        }

        Result<MarketEventDto> eventRes = await _marketEvents
            .GetEventAsync(pick.MarketEventId, cancellationToken)
            .ConfigureAwait(false);
        if (eventRes.IsFailure)
        {
            return Result<(StrategyDetailDto, StrategyPlanDto, PlanPickDto, MarketEventDto)>.Failure(eventRes.Error!);
        }

        return Result<(StrategyDetailDto, StrategyPlanDto, PlanPickDto, MarketEventDto)>.Success(
            (stratRes.Value, activePlanRes.Value, pick, eventRes.Value));
    }
}
