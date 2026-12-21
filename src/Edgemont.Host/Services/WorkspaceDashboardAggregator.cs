using Edgemont.Host.Models;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Host.Services;

/// <summary>
/// Read-only application aggregator powering the Unified Workspace Home dashboard and sidebar hub pages.
/// Coordinates strictly across sibling <c>*.Contracts</c> ports using concurrent per-strategy fan-out
/// (<see cref="Task.WhenAll(IEnumerable{Task})"/>) to eliminate sequential N+1 waterfalls.
/// </summary>
public sealed class WorkspaceDashboardAggregator
{
    private readonly IStrategiesModule _strategies;
    private readonly IPlanningModule _planning;
    private readonly ILedgerModule _ledger;
    private readonly ISettlementsModule _settlements;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="WorkspaceDashboardAggregator"/>.
    /// </summary>
    public WorkspaceDashboardAggregator(
        IStrategiesModule strategies,
        IPlanningModule planning,
        ILedgerModule ledger,
        ISettlementsModule settlements,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(planning);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settlements);
        ArgumentNullException.ThrowIfNull(clock);

        _strategies = strategies;
        _planning = planning;
        _ledger = ledger;
        _settlements = settlements;
        _clock = clock;
    }

    /// <summary>
    /// Aggregates all Strategies, active Goal Plans, prioritized Next Actions, and Skill vs. Results
    /// analytics into a single <see cref="WorkspaceHomeViewModel"/> snapshot.
    /// </summary>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <returns>Populated workspace dashboard view model.</returns>
    public async Task<WorkspaceHomeViewModel> BuildDashboardAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StrategyGoalPaceCardViewModel> cards = await LoadStrategyCardsAsync(cancellationToken).ConfigureAwait(false);

        long totalCashCents = 0;
        long totalReserveCents = 0;
        long totalLockedCents = 0;
        long totalNetPnlCents = 0;
        int activeCount = 0;
        int goalReachedCount = 0;
        int totalScored = 0;
        double weightedAccuracySum = 0.0;
        double weightedMarketSum = 0.0;
        int marketScoredCount = 0;
        int totalBeatMarket = 0;

        List<NextActionItemViewModel> actions = [];
        List<SkillVsResultsRowViewModel> skillRows = new(cards.Count);

        foreach (StrategyGoalPaceCardViewModel card in cards)
        {
            StrategySummaryDto s = card.Strategy;
            totalCashCents += s.Balances.AvailableCash.AmountMinor;
            totalReserveCents += s.Balances.ProtectedReserve.AmountMinor;
            totalLockedCents += s.Balances.LockedInTrades.AmountMinor;
            totalNetPnlCents += s.Balances.NetRealizedPnL.AmountMinor;

            if (s.Status == StrategyStatus.Active)
            {
                activeCount++;
            }
            else if (s.Status == StrategyStatus.GoalReached)
            {
                goalReachedCount++;
            }

            if (card.TrackRecord.TotalScoredForecasts > 0)
            {
                totalScored += card.TrackRecord.TotalScoredForecasts;
                weightedAccuracySum += card.TrackRecord.AverageAccuracyScore * card.TrackRecord.TotalScoredForecasts;
                totalBeatMarket += card.TrackRecord.BeatMarketCount;

                if (card.TrackRecord.AverageMarketAccuracyScore is double mktAvg)
                {
                    weightedMarketSum += mktAvg * card.TrackRecord.TotalScoredForecasts;
                    marketScoredCount += card.TrackRecord.TotalScoredForecasts;
                }
            }

            skillRows.Add(new SkillVsResultsRowViewModel(
                StrategyId: s.StrategyId,
                StrategyName: s.Name,
                ScoredForecasts: card.TrackRecord.TotalScoredForecasts,
                AverageAccuracyScore: card.TrackRecord.TotalScoredForecasts > 0 ? card.TrackRecord.AverageAccuracyScore : null,
                AverageMarketAccuracyScore: card.TrackRecord.AverageMarketAccuracyScore,
                BeatMarketCount: card.TrackRecord.BeatMarketCount,
                TotalGains: s.Balances.TotalGains,
                TotalLosses: s.Balances.TotalLosses,
                TotalFees: s.Balances.TotalFees,
                NetRealizedPnL: s.Balances.NetRealizedPnL));

            if (s.Status is StrategyStatus.Active or StrategyStatus.GoalReached)
            {
                AppendStrategyActions(card, actions);
            }
        }

        actions.Sort((a, b) =>
        {
            int cmp = a.PriorityOrder.CompareTo(b.PriorityOrder);
            return cmp != 0 ? cmp : string.Compare(a.StrategyName, b.StrategyName, StringComparison.OrdinalIgnoreCase);
        });

        double? workspaceAvgAccuracy = totalScored > 0 ? weightedAccuracySum / totalScored : null;
        double? workspaceAvgMarket = marketScoredCount > 0 ? weightedMarketSum / marketScoredCount : null;

        return new WorkspaceHomeViewModel(
            TotalAvailableCash: Money.UsdCents(totalCashCents),
            TotalProtectedReserve: Money.UsdCents(totalReserveCents),
            TotalLockedInTrades: Money.UsdCents(totalLockedCents),
            TotalNetRealizedPnL: Money.UsdCents(totalNetPnlCents),
            ActiveStrategyCount: activeCount,
            GoalReachedCount: goalReachedCount,
            TotalScoredForecasts: totalScored,
            WorkspaceAverageAccuracyScore: workspaceAvgAccuracy,
            WorkspaceAverageMarketScore: workspaceAvgMarket,
            WorkspaceBeatMarketCount: totalBeatMarket,
            Strategies: cards,
            NextActions: actions.Take(12).ToArray(),
            SkillVsResults: skillRows,
            RefreshedAtUtc: _clock.UtcNow);
    }

    /// <summary>
    /// Loads per-Strategy Goal Pace summaries concurrently for workspace hub pages.
    /// </summary>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <returns>Ordered list of Strategy summaries with plan, lot, and track record counts.</returns>
    public async Task<IReadOnlyList<StrategyGoalPaceCardViewModel>> LoadStrategyCardsAsync(
        CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<StrategySummaryDto>> listRes = await _strategies
            .ListStrategiesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (listRes.IsFailure || listRes.Value.Count == 0)
        {
            return [];
        }

        Task<StrategyGoalPaceCardViewModel>[] cardTasks = listRes.Value
            .Select(s => LoadSingleStrategyCardAsync(s, cancellationToken))
            .ToArray();

        StrategyGoalPaceCardViewModel[] cards = await Task.WhenAll(cardTasks).ConfigureAwait(false);

        return cards
            .OrderBy(c => StatusSortOrder(c.Strategy.Status))
            .ThenBy(c => c.Strategy.TargetDate)
            .ThenBy(c => c.Strategy.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<StrategyGoalPaceCardViewModel> LoadSingleStrategyCardAsync(
        StrategySummaryDto strategy,
        CancellationToken cancellationToken)
    {
        StrategyId id = strategy.StrategyId;

        Task<Result<StrategyPlanDto?>> activePlanTask = _planning.GetActivePlanAsync(id, cancellationToken);
        Task<Result<StrategyPlanDto?>> draftPlanTask = _planning.GetLatestDraftAsync(id, cancellationToken);
        Task<Result<IReadOnlyList<PositionLotDto>>> lotsTask = _ledger.GetPositionLotsAsync(id, cancellationToken);
        Task<Result<IReadOnlyList<SettlementEventDto>>> settlementsTask = _settlements.ListSettlementsForStrategyAsync(id, cancellationToken);
        Task<Result<TrackRecordSummaryDto>> trackRecordTask = _settlements.GetTrackRecordAsync(id, cancellationToken);

        await Task.WhenAll(activePlanTask, draftPlanTask, lotsTask, settlementsTask, trackRecordTask).ConfigureAwait(false);

        StrategyPlanDto? activePlan = activePlanTask.Result.IsSuccess ? activePlanTask.Result.Value : null;
        StrategyPlanDto? draftPlan = draftPlanTask.Result.IsSuccess ? draftPlanTask.Result.Value : null;
        IReadOnlyList<PositionLotDto> lots = lotsTask.Result.IsSuccess ? lotsTask.Result.Value : [];
        IReadOnlyList<SettlementEventDto> settlements = settlementsTask.Result.IsSuccess ? settlementsTask.Result.Value : [];
        TrackRecordSummaryDto trackRecord = trackRecordTask.Result.IsSuccess
            ? trackRecordTask.Result.Value
            : new TrackRecordSummaryDto(id, 0, 0.0, null, 0, []);

        int openLots = lots.Count(l => l.Status is LotStatus.Open or LotStatus.SettlementStaged);
        int pendingSettlements = settlements.Count(se => se.Status == SettlementStatus.Staged);
        int pendingPicks = activePlan?.Picks.Count(p => p.Status == PlanPickStatus.PendingPlaybook) ?? 0;

        return new StrategyGoalPaceCardViewModel(
            Strategy: strategy,
            ActivePlan: activePlan,
            DraftPlan: draftPlan,
            OpenLotCount: openLots,
            PendingSettlementCount: pendingSettlements,
            PendingPickCount: pendingPicks,
            TrackRecord: trackRecord);
    }

    private static void AppendStrategyActions(
        StrategyGoalPaceCardViewModel card,
        List<NextActionItemViewModel> actions)
    {
        StrategySummaryDto s = card.Strategy;

        if (card.PendingSettlementCount > 0)
        {
            string noun = card.PendingSettlementCount == 1 ? "settlement" : "settlements";
            actions.Add(new NextActionItemViewModel(
                Kind: NextActionKind.ConfirmSettlement,
                PriorityOrder: 1,
                StrategyId: s.StrategyId,
                StrategyName: s.Name,
                Title: $"Confirm {card.PendingSettlementCount} pending {noun}",
                Detail: "Review resolved payout details and release settled cash back to Available Cash.",
                ActionLabel: "Review Settlements",
                ActionUrl: $"/strategies/{s.StrategyId}/trades",
                BadgeText: "Settlement Due",
                BadgeTone: "danger"));
        }

        if (card.DraftPlan is not null && card.DraftPlan.Status == PlanStatus.DraftRecommendation)
        {
            actions.Add(new NextActionItemViewModel(
                Kind: NextActionKind.ApproveDraftPlan,
                PriorityOrder: 2,
                StrategyId: s.StrategyId,
                StrategyName: s.Name,
                Title: "Review & approve draft Goal Plan",
                Detail: $"{card.DraftPlan.Picks.Count} shortlisted events totaling {card.DraftPlan.TotalAllocated.FormatPlain()} awaiting your confirmation.",
                ActionLabel: "Review Plan",
                ActionUrl: $"/strategies/{s.StrategyId}/plan",
                BadgeText: "Needs Approval",
                BadgeTone: "warning"));
        }

        if (card.ActivePlan is not null)
        {
            foreach (PlanPickDto pick in card.ActivePlan.Picks
                         .Where(p => p.Status == PlanPickStatus.PendingPlaybook)
                         .OrderBy(p => p.ResearchPriorityRank)
                         .Take(3))
            {
                string closeLabel = pick.CloseAt is DateTimeOffset closeAt
                    ? $" · Closes {closeAt:MMM d}"
                    : string.Empty;

                actions.Add(new NextActionItemViewModel(
                    Kind: NextActionKind.RunPlaybookPick,
                    PriorityOrder: 3,
                    StrategyId: s.StrategyId,
                    StrategyName: s.Name,
                    Title: pick.EventTitle,
                    Detail: $"Budget envelope: {pick.RemainingEnvelope.FormatPlain()} · {pick.ResearchPriorityLabel}{closeLabel}",
                    ActionLabel: "Open Playbook",
                    ActionUrl: $"/strategies/{s.StrategyId}/picks/{pick.PickId}/playbook",
                    BadgeText: $"Priority #{pick.ResearchPriorityRank}",
                    BadgeTone: "primary"));
            }
        }
        else if (card.DraftPlan is null && s.Status == StrategyStatus.Active)
        {
            actions.Add(new NextActionItemViewModel(
                Kind: NextActionKind.BuildGoalPlan,
                PriorityOrder: 5,
                StrategyId: s.StrategyId,
                StrategyName: s.Name,
                Title: "Sync events and build your Goal Plan",
                Detail: $"{s.Balances.AvailableCash.FormatPlain()} Available Cash ready to allocate toward your {s.FinancialGoal.FormatPlain()} goal.",
                ActionLabel: "Build Goal Plan",
                ActionUrl: $"/strategies/{s.StrategyId}/plan",
                BadgeText: "No Plan Yet",
                BadgeTone: "secondary"));
        }

        if (card.OpenLotCount > 0 && card.PendingSettlementCount == 0)
        {
            string tradeWord = card.OpenLotCount == 1 ? "open trade" : "open trades";
            actions.Add(new NextActionItemViewModel(
                Kind: NextActionKind.MonitorOpenTrade,
                PriorityOrder: 4,
                StrategyId: s.StrategyId,
                StrategyName: s.Name,
                Title: $"Monitor {card.OpenLotCount} {tradeWord}",
                Detail: $"{s.Balances.LockedInTrades.FormatPlain()} locked in active positions. Record an early sale or stage settlement at deadline.",
                ActionLabel: "View Trades",
                ActionUrl: $"/strategies/{s.StrategyId}/trades",
                BadgeText: "Active Trade",
                BadgeTone: "info"));
        }
    }

    private static int StatusSortOrder(StrategyStatus status) => status switch
    {
        StrategyStatus.Active => 0,
        StrategyStatus.GoalReached => 1,
        StrategyStatus.Paused => 2,
        StrategyStatus.Archived => 3,
        _ => 4,
    };
}
