using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Domain;

/// <summary>
/// Envelope-bounded whole-contract option sizer powered by <see cref="IWheelMathEngine"/>.
/// Guarantees that every recommended and confirmed trade satisfies:
/// <list type="bullet">
///   <item><c>total_cost = contracts * unit_cost + entry_fee &lt;= min(pick_remaining_envelope, available_cash, max_per_event)</c></item>
///   <item>ROI is always computed against all-in invested capital (<c>principal + entry_fee</c>)</item>
///   <item>Order-book VWAP slippage is checked against top-of-book depth before finalizing contract counts</item>
/// </list>
/// </summary>
public sealed class EnvelopeOptionSizer
{
    private readonly IWheelMathEngine _wheelMath;

    /// <summary>Initializes a new instance of <see cref="EnvelopeOptionSizer"/>.</summary>
    public EnvelopeOptionSizer(IWheelMathEngine wheelMath)
    {
        ArgumentNullException.ThrowIfNull(wheelMath);
        _wheelMath = wheelMath;
    }

    /// <summary>
    /// Computes the strict effective minor-unit budget envelope:
    /// <c>min(pickRemainingEnvelope, availableCash, maxPerEvent)</c>, floored at zero.
    /// </summary>
    public static Money ComputeEffectiveEnvelope(
        Money pickRemainingEnvelope,
        Money availableCash,
        Money maxPerEvent)
    {
        long cap = Math.Min(pickRemainingEnvelope.AmountMinor, Math.Min(availableCash.AmountMinor, maxPerEvent.AmountMinor));
        return new Money(Math.Max(0L, cap), pickRemainingEnvelope.Currency);
    }

    /// <summary>
    /// Sizes whole-contract recommendations strictly within <paramref name="effectiveEnvelope"/>,
    /// applying risk-posture scaling, uncertainty shrinkage, fee stripping, and optional order-book VWAP slippage checks.
    /// </summary>
    public (PlaybookAction Action, IReadOnlyList<TradeRecommendationDto> Recommendations, string SummaryText) SizeRecommendations(
        MarketEventDto marketEvent,
        IReadOnlyList<PlaybookOptionAnalysisDto> options,
        Money effectiveEnvelope,
        RiskPosture riskPosture,
        double confidenceFactor,
        IReadOnlyDictionary<string, OrderBookSnapshotDto>? orderBooks = null)
    {
        ArgumentNullException.ThrowIfNull(marketEvent);
        ArgumentNullException.ThrowIfNull(options);

        if (effectiveEnvelope.AmountMinor <= 0)
        {
            return (
                PlaybookAction.Skip,
                [],
                "No remaining budget is available in this pick's envelope. Skip this event or free cash before trading.");
        }

        (double fractionScale, double uncertaintyAversion, double minEdgeThreshold) = riskPosture switch
        {
            RiskPosture.Conservative => (0.25, 1.25, 0.035),
            RiskPosture.Moderate => (0.45, 0.75, 0.025),
            RiskPosture.Aggressive => (0.65, 0.40, 0.015),
            _ => (0.40, 0.75, 0.025),
        };

        // Uncertainty variance shrinks as user confidence rises
        double baseVariance = Math.Pow(Math.Max(0.02, (1.0 - confidenceFactor) * 0.25), 2);
        Dictionary<string, ChildMarketDto> childByTicker = marketEvent.ChildMarkets
            .ToDictionary(m => m.MarketTicker, StringComparer.OrdinalIgnoreCase);

        // Evaluate best side (YES vs NO) per contract after fees
        List<(PlaybookOptionAnalysisDto Option, PositionSide Side, double ModelProb, double EffAsk, double RawEdge, double Shrinkage)> candidates = [];

        foreach (PlaybookOptionAnalysisDto opt in options)
        {
            double yesModel = opt.ForecastProbability;
            double noModel = 1.0 - yesModel;
            double yesEdge = yesModel - opt.EffectiveYesAsk;
            double noEdge = noModel - opt.EffectiveNoAsk;

            if (yesEdge >= noEdge && yesEdge > 0.005)
            {
                double shrink = ComputeShrinkage(yesModel, baseVariance, opt.EffectiveYesAsk);
                candidates.Add((opt, PositionSide.Yes, yesModel, opt.EffectiveYesAsk, yesEdge, shrink));
            }
            else if (noEdge > 0.005)
            {
                double shrink = ComputeShrinkage(noModel, baseVariance, opt.EffectiveNoAsk);
                candidates.Add((opt, PositionSide.No, noModel, opt.EffectiveNoAsk, noEdge, shrink));
            }
        }

        if (candidates.Count == 0)
        {
            return (
                PlaybookAction.Skip,
                [],
                "Your forecast aligns closely with current market prices after fees. Consider skipping this event and releasing its budget back to your Goal Plan.");
        }

        candidates.Sort((a, b) => (b.RawEdge * b.Shrinkage).CompareTo(a.RawEdge * a.Shrinkage));

        // If top candidate has only a razor-thin edge below posture threshold, place on Watchlist
        var top = candidates[0];
        if (top.RawEdge < minEdgeThreshold)
        {
            return (
                PlaybookAction.Watchlist,
                [],
                $"Small positive edge detected on {top.Option.Label} ({top.RawEdge * 100.0:0.1} percentage points after fees), below your {riskPosture.ToDisplayLabel()} threshold. Watch for a better entry price or skip.");
        }

        // Compute multi-outcome fractions via native engine when 2+ mutually exclusive YES legs qualify
        double[] targetFractions = ComputeTargetEnvelopeFractions(
            marketEvent,
            candidates,
            baseVariance,
            uncertaintyAversion,
            fractionScale,
            childByTicker);

        List<TradeRecommendationDto> recommendations = [];
        long remainingEnvelopeCents = effectiveEnvelope.AmountMinor;

        int maxLegs = marketEvent.MutuallyExclusive ? Math.Min(2, candidates.Count) : 1;
        for (int i = 0; i < maxLegs && remainingEnvelopeCents > 0; i++)
        {
            var cand = candidates[i];
            if (!childByTicker.TryGetValue(cand.Option.MarketTicker, out ChildMarketDto? child))
            {
                continue;
            }

            double frac = targetFractions[i];
            if (frac <= 0.0)
            {
                continue;
            }

            long legBudgetCents = Math.Min(
                remainingEnvelopeCents,
                Math.Max(100L, (long)Math.Floor(effectiveEnvelope.AmountMinor * frac)));

            OrderBookSnapshotDto? book = orderBooks is not null &&
                                         orderBooks.TryGetValue(cand.Option.MarketTicker, out OrderBookSnapshotDto? snap)
                ? snap
                : null;

            TradeRecommendationDto? rec = BuildWholeContractRecommendation(
                marketEvent.Venue,
                child,
                cand.Option.Label,
                cand.Side,
                cand.ModelProb,
                legBudgetCents,
                effectiveEnvelope.Currency,
                book);

            if (rec is not null && rec.Contracts > 0 && rec.TotalCost.AmountMinor <= remainingEnvelopeCents)
            {
                recommendations.Add(rec);
                remainingEnvelopeCents -= rec.TotalCost.AmountMinor;
            }
        }

        if (recommendations.Count == 0)
        {
            return (
                PlaybookAction.Watchlist,
                [],
                $"Available envelope ({effectiveEnvelope.FormatPlain()}) is too small to buy a full contract after fees on {top.Option.Label}.");
        }

        PlaybookAction action = recommendations.Count > 1
            ? PlaybookAction.BracketSplit
            : (recommendations[0].Side == PositionSide.Yes ? PlaybookAction.BuyYes : PlaybookAction.BuyNo);

        TradeRecommendationDto primary = recommendations[0];
        string sideLabel = primary.Side == PositionSide.Yes ? "YES" : "NO";
        string summary = recommendations.Count > 1
            ? $"Recommended split across {recommendations.Count} brackets using {new Money(recommendations.Sum(r => r.TotalCost.AmountMinor), effectiveEnvelope.Currency).FormatPlain()} of your {effectiveEnvelope.FormatPlain()} envelope."
            : $"Buy {primary.Contracts} {sideLabel} contract(s) on {primary.OptionLabel} at {primary.UnitCost.FormatPlain()} each (all-in cost {primary.TotalCost.FormatPlain()} including {primary.EstimatedFee.FormatPlain()} fees; projected return {primary.ExpectedRoiPercent:0.1}%).";

        return (action, recommendations, summary);
    }

    /// <summary>
    /// Builds a single whole-contract trade quote and verifies exact all-in cost, ROI on all-in capital,
    /// and order-book VWAP slippage strictly bounded by <paramref name="maxBudgetMinor"/>.
    /// </summary>
    public static TradeRecommendationDto? BuildWholeContractRecommendation(
        MarketVenue venue,
        ChildMarketDto child,
        string optionLabel,
        PositionSide side,
        double modelProbForSide,
        long maxBudgetMinor,
        Currency currency,
        OrderBookSnapshotDto? orderBook,
        int? requestedContractsOverride = null)
    {
        ushort topAskBps = side == PositionSide.Yes
            ? child.YesAskBps
            : (child.NoAskBps > 0 ? child.NoAskBps : (ushort)Math.Clamp(10_000 - child.YesBidBps, 1, 9_999));

        if (topAskBps == 0 || topAskBps >= 10_000)
        {
            return null;
        }

        (FeeScheduleKind feeKind, double feeRate) = PlaybookCalculationEngine.ResolveFeeSchedule(venue, child);
        long topUnitCostCents = Math.Max(1L, (long)Math.Ceiling(topAskBps / 100.0));
        long feePerContractCents = PlaybookCalculationEngine.EstimateEntryFeeCents(topAskBps / 10_000.0, feeKind, feeRate);
        long allInPerContractCents = topUnitCostCents + feePerContractCents;

        if (allInPerContractCents <= 0 || maxBudgetMinor < allInPerContractCents)
        {
            return null;
        }

        int maxAffordable = (int)Math.Min(int.MaxValue, maxBudgetMinor / allInPerContractCents);
        int contracts = requestedContractsOverride.HasValue
            ? Math.Clamp(requestedContractsOverride.Value, 0, maxAffordable)
            : maxAffordable;

        if (contracts <= 0)
        {
            return null;
        }

        // Check order-book VWAP slippage and step down contracts if VWAP pushes cost over maxBudgetMinor
        OrderBookSlippageCheckDto slippage = EvaluateOrderBookSlippage(child, side, contracts, topAskBps, orderBook);
        while (contracts > 0)
        {
            long vwapUnitCostCents = Math.Max(1L, (long)Math.Ceiling(slippage.EffectiveVwapPriceBps / 100.0));
            long vwapFeeCents = PlaybookCalculationEngine.EstimateEntryFeeCents(slippage.EffectiveVwapPriceBps / 10_000.0, feeKind, feeRate) * contracts;
            long vwapTotalCostCents = (vwapUnitCostCents * contracts) + vwapFeeCents;

            if (vwapTotalCostCents <= maxBudgetMinor)
            {
                long grossPayoutIfWinCents = contracts * 100L;
                long maxNetProfitCents = Math.Max(0L, grossPayoutIfWinCents - vwapTotalCostCents);
                double expectedPayoutCents = modelProbForSide * grossPayoutIfWinCents;
                // ROI strictly against all-in invested capital (principal + entry_fee)
                double expectedRoiPct = vwapTotalCostCents > 0
                    ? ((expectedPayoutCents - vwapTotalCostCents) / vwapTotalCostCents) * 100.0
                    : 0.0;
                double breakEvenProb = grossPayoutIfWinCents > 0
                    ? (double)vwapTotalCostCents / grossPayoutIfWinCents
                    : 1.0;

                return new TradeRecommendationDto(
                    MarketTicker: child.MarketTicker,
                    OptionLabel: optionLabel,
                    Side: side,
                    Contracts: contracts,
                    UnitCost: new Money(vwapUnitCostCents, currency),
                    EstimatedFee: new Money(vwapFeeCents, currency),
                    TotalCost: new Money(vwapTotalCostCents, currency),
                    MaxNetProfitIfWin: new Money(maxNetProfitCents, currency),
                    ExpectedRoiPercent: Math.Round(expectedRoiPct, 2),
                    ModelProbability: Math.Clamp(modelProbForSide, 0.001, 0.999),
                    MarketBreakEvenProbability: Math.Clamp(breakEvenProb, 0.001, 0.999),
                    SlippageCheck: slippage);
            }

            contracts--;
            if (contracts > 0)
            {
                slippage = EvaluateOrderBookSlippage(child, side, contracts, topAskBps, orderBook);
            }
        }

        return null;
    }

    /// <summary>
    /// Simulates a volume-weighted average execution price across an on-demand order book
    /// (or falls back cleanly to top-of-book depth from the synced contract).
    /// </summary>
    public static OrderBookSlippageCheckDto EvaluateOrderBookSlippage(
        ChildMarketDto child,
        PositionSide side,
        long requestedContracts,
        ushort topAskBps,
        OrderBookSnapshotDto? orderBook)
    {
        long topAvail = Math.Max(0L, (long)Math.Floor(child.YesAskSizeFp));
        if (orderBook is null)
        {
            bool exceeds = topAvail > 0 && requestedContracts > topAvail;
            string summary = exceeds
                ? $"Order of {requestedContracts} contracts exceeds top-of-book depth ({topAvail} available); live order book check recommended."
                : $"Fits inside top-of-book depth ({(topAvail > 0 ? topAvail : requestedContracts)} contracts available at {topAskBps / 100.0:0.0}c).";

            return new OrderBookSlippageCheckDto(
                UsedLiveOrderBook: false,
                RequestedContracts: requestedContracts,
                TopOfBookAvailableContracts: topAvail,
                FillableContracts: topAvail > 0 ? Math.Min(requestedContracts, topAvail) : requestedContracts,
                TopOfBookPriceBps: topAskBps,
                EffectiveVwapPriceBps: topAskBps,
                SlippageBps: 0,
                ExceedsTopOfBookDepth: exceeds,
                Summary: summary);
        }

        IReadOnlyList<OrderBookLevelDto> levels = side == PositionSide.Yes ? orderBook.YesAsks : orderBook.NoAsks;
        if (levels.Count == 0)
        {
            return new OrderBookSlippageCheckDto(
                UsedLiveOrderBook: true,
                RequestedContracts: requestedContracts,
                TopOfBookAvailableContracts: topAvail,
                FillableContracts: 0,
                TopOfBookPriceBps: topAskBps,
                EffectiveVwapPriceBps: topAskBps,
                SlippageBps: 0,
                ExceedsTopOfBookDepth: true,
                Summary: "Live order book currently shows no resting asks on this side.");
        }

        List<OrderBookLevelDto> sortedAsks = levels
            .Where(l => l.PriceBps > 0 && l.PriceBps < 10_000 && l.SizeContracts > 0m)
            .OrderBy(l => l.PriceBps)
            .ToList();

        if (sortedAsks.Count == 0)
        {
            return new OrderBookSlippageCheckDto(
                UsedLiveOrderBook: true,
                RequestedContracts: requestedContracts,
                TopOfBookAvailableContracts: 0,
                FillableContracts: 0,
                TopOfBookPriceBps: topAskBps,
                EffectiveVwapPriceBps: topAskBps,
                SlippageBps: 0,
                ExceedsTopOfBookDepth: true,
                Summary: "Live order book has no executable ask levels.");
        }

        ushort bestBookBps = sortedAsks[0].PriceBps;
        long bestLevelSize = (long)Math.Floor(sortedAsks[0].SizeContracts);
        long remaining = requestedContracts;
        long filled = 0;
        double weightedPriceSum = 0.0;

        foreach (OrderBookLevelDto level in sortedAsks)
        {
            if (remaining <= 0)
            {
                break;
            }

            long availAtLevel = (long)Math.Floor(level.SizeContracts);
            if (availAtLevel <= 0)
            {
                continue;
            }

            long take = Math.Min(remaining, availAtLevel);
            weightedPriceSum += take * (double)level.PriceBps;
            filled += take;
            remaining -= take;
        }

        ushort vwapBps = filled > 0
            ? (ushort)Math.Clamp(Math.Ceiling(weightedPriceSum / filled), 1, 9_999)
            : bestBookBps;
        int slippageBps = vwapBps - bestBookBps;
        bool exceedsTop = requestedContracts > bestLevelSize;

        string liveSummary = filled < requestedContracts
            ? $"Only {filled} of {requestedContracts} contracts are currently available across the order book (average price {vwapBps / 100.0:0.1}c, +{slippageBps / 100.0:0.1}c slippage)."
            : slippageBps > 0
                ? $"Walks past top level ({bestLevelSize} available); estimated average fill {vwapBps / 100.0:0.1}c (+{slippageBps / 100.0:0.1}c slippage)."
                : $"Full order ({requestedContracts} contracts) fills at the top ask ({bestBookBps / 100.0:0.1}c) with zero slippage.";

        return new OrderBookSlippageCheckDto(
            UsedLiveOrderBook: true,
            RequestedContracts: requestedContracts,
            TopOfBookAvailableContracts: bestLevelSize,
            FillableContracts: filled,
            TopOfBookPriceBps: bestBookBps,
            EffectiveVwapPriceBps: vwapBps,
            SlippageBps: Math.Max(0, slippageBps),
            ExceedsTopOfBookDepth: exceedsTop,
            Summary: liveSummary);
    }

    private double ComputeShrinkage(double modelProb, double posteriorVariance, double effectiveAsk)
    {
        Result<double> res = _wheelMath.ComputeBakerMcHaleShrinkage(modelProb, posteriorVariance, effectiveAsk);
        return res.IsSuccess ? Math.Clamp(res.Value, 0.1, 1.0) : 0.75;
    }

    private double[] ComputeTargetEnvelopeFractions(
        MarketEventDto marketEvent,
        List<(PlaybookOptionAnalysisDto Option, PositionSide Side, double ModelProb, double EffAsk, double RawEdge, double Shrinkage)> candidates,
        double baseVariance,
        double uncertaintyAversion,
        double fractionScale,
        Dictionary<string, ChildMarketDto> childByTicker)
    {
        int n = candidates.Count;
        double[] fractions = new double[n];

        if (n >= 2 && marketEvent.MutuallyExclusive && candidates.All(c => c.Side == PositionSide.Yes))
        {
            double[] bids = new double[n];
            double[] asks = new double[n];
            double[] fees = new double[n];
            double[] p = new double[n];
            double[] v = new double[n];

            (FeeScheduleKind feeKind, _) = PlaybookCalculationEngine.ResolveFeeSchedule(
                marketEvent.Venue,
                childByTicker[candidates[0].Option.MarketTicker]);

            double pSum = 0.0;
            for (int i = 0; i < n; i++)
            {
                ChildMarketDto c = childByTicker[candidates[i].Option.MarketTicker];
                bids[i] = Math.Clamp(c.YesBidBps / 10_000.0, 0.005, 0.995);
                asks[i] = Math.Clamp(c.YesAskBps / 10_000.0, 0.005, 0.995);
                (_, fees[i]) = PlaybookCalculationEngine.ResolveFeeSchedule(marketEvent.Venue, c);
                p[i] = candidates[i].ModelProb;
                v[i] = baseVariance;
                pSum += p[i];
            }

            if (pSum > 1.0)
            {
                for (int i = 0; i < n; i++)
                {
                    p[i] /= pSum;
                }
            }

            Result<MultiOutcomeKellyResult> opt = _wheelMath.OptimizeMultiOutcomeKelly(
                bids,
                asks,
                fees,
                p,
                v,
                feeKind,
                uncertaintyAversion,
                fractionScale,
                maxTotalFraction: 1.0);

            if (opt.IsSuccess && opt.Value.TotalAllocatedFraction > 1e-6)
            {
                for (int i = 0; i < n; i++)
                {
                    fractions[i] = Math.Clamp(opt.Value.KellyFractions[i], 0.0, 1.0);
                }

                return fractions;
            }
        }

        // Binary / single-leg shrunk optimal fraction scaled to pick envelope
        for (int i = 0; i < n; i++)
        {
            var c = candidates[i];
            double denom = Math.Max(0.05, 1.0 - c.EffAsk);
            double rawFrac = Math.Clamp((c.ModelProb - c.EffAsk) / denom, 0.0, 1.0);
            fractions[i] = Math.Clamp(rawFrac * c.Shrinkage * fractionScale * 2.5, 0.05, 1.0);
        }

        return fractions;
    }
}
