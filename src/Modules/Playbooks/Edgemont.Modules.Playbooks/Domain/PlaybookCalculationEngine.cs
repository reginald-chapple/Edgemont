using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Domain;

/// <summary>
/// Pure domain calculation engine that maps each of the 14 forecasting archetypes onto
/// <see cref="IWheelMathEngine"/> native mathematical models, enforces probability simplex coherence,
/// and strips exchange fees and market overround to produce per-option edge diagnostics.
/// </summary>
public sealed class PlaybookCalculationEngine
{
    private readonly IWheelMathEngine _wheelMath;

    /// <summary>Initializes a new instance of <see cref="PlaybookCalculationEngine"/>.</summary>
    public PlaybookCalculationEngine(IWheelMathEngine wheelMath)
    {
        ArgumentNullException.ThrowIfNull(wheelMath);
        _wheelMath = wheelMath;
    }

    /// <summary>
    /// Computes calibrated model probabilities and fee-adjusted market comparisons for all open
    /// child contracts on <paramref name="marketEvent"/>.
    /// </summary>
    public Result<(IReadOnlyList<PlaybookOptionAnalysisDto> Options, bool MarginAdjusted, double ConfidenceFactor)> AnalyzeEvent(
        MarketEventDto marketEvent,
        ArchetypeSlug archetype,
        IReadOnlyDictionary<string, double> normalizedInputs,
        Currency currency)
    {
        ArgumentNullException.ThrowIfNull(marketEvent);
        ArgumentNullException.ThrowIfNull(normalizedInputs);

        List<ChildMarketDto> activeMarkets = marketEvent.ChildMarkets
            .Where(m => m.Status == MarketStatus.Open && m.YesAskBps > 0 && m.YesAskBps < 10_000)
            .ToList();

        if (activeMarkets.Count == 0)
        {
            // Fallback to all child markets if none are flagged open with valid asks
            activeMarkets = marketEvent.ChildMarkets.ToList();
        }

        if (activeMarkets.Count == 0)
        {
            return Result<(IReadOnlyList<PlaybookOptionAnalysisDto>, bool, double)>.Failure(
                DomainError.Validation("playbooks.no_markets", "This event has no tradable contracts to evaluate."));
        }

        Result<double[]> rawProbsRes = ComputeArchetypeProbabilities(archetype, activeMarkets, normalizedInputs);
        if (rawProbsRes.IsFailure)
        {
            return Result<(IReadOnlyList<PlaybookOptionAnalysisDto>, bool, double)>.Failure(rawProbsRes.Error!);
        }

        double[] modelProbs = AlignProbabilitiesToMarkets(rawProbsRes.Value, activeMarkets.Count, marketEvent.MutuallyExclusive);
        (double[] impliedProbs, bool marginAdjusted) = ComputeMarketImpliedProbabilities(marketEvent, activeMarkets);

        List<PlaybookOptionAnalysisDto> options = new(activeMarkets.Count);
        for (int i = 0; i < activeMarkets.Count; i++)
        {
            ChildMarketDto child = activeMarkets[i];
            (FeeScheduleKind feeKind, double feeRate) = ResolveFeeSchedule(marketEvent.Venue, child);

            double yesBid = ClampQuote(child.YesBidBps / 10_000.0);
            double yesAsk = ClampQuote(child.YesAskBps / 10_000.0);
            double noBid = ClampQuote((child.NoBidBps > 0 ? child.NoBidBps : Math.Max(0, 10_000 - child.YesAskBps)) / 10_000.0);
            double noAsk = ClampQuote((child.NoAskBps > 0 ? child.NoAskBps : Math.Max(1, 10_000 - child.YesBidBps)) / 10_000.0);

            Result<EffectiveQuote> yesEff = _wheelMath.ComputeEffectiveBidAsk(yesBid, yesAsk, feeRate, feeKind);
            Result<EffectiveQuote> noEff = _wheelMath.ComputeEffectiveBidAsk(noBid, noAsk, feeRate, feeKind);

            double effectiveYesAsk = yesEff.IsSuccess ? yesEff.Value.EffectiveAsk : yesAsk;
            double effectiveNoAsk = noEff.IsSuccess ? noEff.Value.EffectiveAsk : noAsk;

            long estimatedFeeCents = EstimateEntryFeeCents(yesAsk, feeKind, feeRate);
            string label = !string.IsNullOrWhiteSpace(child.YesSubTitle) ? child.YesSubTitle : child.Title;

            options.Add(new PlaybookOptionAnalysisDto(
                MarketTicker: child.MarketTicker,
                Label: label,
                ForecastProbability: Math.Clamp(modelProbs[i], 0.001, 0.999),
                MarketImpliedProbability: Math.Clamp(impliedProbs[i], 0.001, 0.999),
                EdgePoints: modelProbs[i] - impliedProbs[i],
                YesBidBps: child.YesBidBps,
                YesAskBps: child.YesAskBps,
                NoBidBps: child.NoBidBps > 0 ? child.NoBidBps : (ushort)Math.Clamp(10_000 - child.YesAskBps, 0, 10_000),
                NoAskBps: child.NoAskBps > 0 ? child.NoAskBps : (ushort)Math.Clamp(10_000 - child.YesBidBps, 0, 10_000),
                EffectiveYesAsk: effectiveYesAsk,
                EffectiveNoAsk: effectiveNoAsk,
                EstimatedEntryFeePerContract: new Money(estimatedFeeCents, currency)));
        }

        double confidencePct = normalizedInputs.TryGetValue("confidence_level", out double conf) ? conf : 65.0;
        double confidenceFactor = Math.Clamp(confidencePct / 100.0, 0.25, 0.95);

        return Result<(IReadOnlyList<PlaybookOptionAnalysisDto>, bool, double)>.Success(
            (options, marginAdjusted, confidenceFactor));
    }

    /// <summary>Resolves the venue fee schedule and fee rate for a child contract.</summary>
    internal static (FeeScheduleKind Kind, double Rate) ResolveFeeSchedule(MarketVenue venue, ChildMarketDto child)
    {
        if (child.FeeWaiverExpirationTime.HasValue && child.FeeWaiverExpirationTime.Value > DateTimeOffset.UtcNow)
        {
            return (FeeScheduleKind.None, 0.0);
        }

        if (child.FeeMultiplierOverride.HasValue && child.FeeMultiplierOverride.Value >= 0m)
        {
            double rate = (double)child.FeeMultiplierOverride.Value;
            return string.Equals(child.FeeTypeOverride, "flat", StringComparison.OrdinalIgnoreCase)
                ? (FeeScheduleKind.FlatNotional, rate)
                : (FeeScheduleKind.QuadraticVariance, rate);
        }

        return venue switch
        {
            MarketVenue.Kalshi => (FeeScheduleKind.QuadraticVariance, 0.07),
            MarketVenue.Polymarket => (FeeScheduleKind.None, 0.0),
            _ => (FeeScheduleKind.None, 0.0),
        };
    }

    /// <summary>Computes conservative whole-cent entry fee per contract in minor units.</summary>
    internal static long EstimateEntryFeeCents(double askProb, FeeScheduleKind feeKind, double feeRate)
    {
        double p = Math.Clamp(askProb, 0.0001, 0.9999);
        double feeDollars = feeKind switch
        {
            FeeScheduleKind.QuadraticVariance => feeRate * p * (1.0 - p),
            FeeScheduleKind.FlatNotional => feeRate * p,
            FeeScheduleKind.GrossWinnings => 0.0,
            _ => 0.0,
        };

        return feeDollars <= 0.0 ? 0L : (long)Math.Ceiling(feeDollars * 100.0);
    }

    private Result<double[]> ComputeArchetypeProbabilities(
        ArchetypeSlug archetype,
        List<ChildMarketDto> markets,
        IReadOnlyDictionary<string, double> inputs)
    {
        int n = markets.Count;
        return archetype switch
        {
            ArchetypeSlug.SportsH2h => ComputeSportsH2h(inputs),
            ArchetypeSlug.SportsThreeWay => ComputeSportsThreeWay(inputs),
            ArchetypeSlug.SportsField => ComputeSportsField(n, inputs),
            ArchetypeSlug.ElectionsPlurality => ComputeElectionsPlurality(n, inputs),
            ArchetypeSlug.ElectionsMultistate => ComputeElectionsMultistate(inputs),
            ArchetypeSlug.ElectionsChoice => ComputeElectionsChoice(n, inputs),
            ArchetypeSlug.MacroPolicyOrdered => ComputeMacroPolicyOrdered(n, inputs),
            ArchetypeSlug.MacroRangeLadder => ComputeMacroRangeLadder(markets, inputs),
            ArchetypeSlug.AssetsTerminalBrackets => ComputeAssetsTerminalBrackets(markets, inputs),
            ArchetypeSlug.AssetsBarrierTouch => ComputeAssetsBarrierTouch(n, inputs),
            ArchetypeSlug.WeatherEnsembleExtremes => ComputeWeatherEnsemble(markets, inputs),
            ArchetypeSlug.CountsBrackets => ComputeCountsBrackets(markets, inputs),
            ArchetypeSlug.CountsDeadline => ComputeCountsDeadline(inputs),
            ArchetypeSlug.CountsCompetingRisks => ComputeCountsCompetingRisks(n, inputs),
            _ => Result<double[]>.Failure(DomainError.Validation("playbooks.archetype_unsupported", "Unsupported forecast style.")),
        };
    }

    private Result<double[]> ComputeSportsH2h(IReadOnlyDictionary<string, double> inputs)
    {
        Result<double> elo = _wheelMath.ComputeEloWinProbability(
            inputs["team_a_rating"],
            inputs["team_b_rating"],
            inputs["home_advantage"],
            scale: 400.0);

        return elo.IsSuccess
            ? Result<double[]>.Success([elo.Value, 1.0 - elo.Value])
            : Result<double[]>.Failure(elo.Error!);
    }

    private Result<double[]> ComputeSportsThreeWay(IReadOnlyDictionary<string, double> inputs)
    {
        double home = inputs["home_expected_goals"];
        double away = inputs["away_expected_goals"];
        double rhoMin = Math.Max(-1.0 / home, -1.0 / away) + 1e-4;
        double rhoMax = Math.Min(1.0, 1.0 / (home * away)) - 1e-4;
        double rho = Math.Clamp(inputs["draw_tightness"], rhoMin, rhoMax);

        Result<ThreeWayOutcomeResult> res = _wheelMath.ComputeDixonColesMatchProbabilities(home, away, rho);
        return res.IsSuccess
            ? Result<double[]>.Success([res.Value.ProbHomeWin, res.Value.ProbDraw, res.Value.ProbAwayWin])
            : Result<double[]>.Failure(res.Error!);
    }

    private Result<double[]> ComputeSportsField(int marketCount, IReadOnlyDictionary<string, double> inputs)
    {
        int fieldCount = Math.Max(2, marketCount);
        double[] abilities = new double[fieldCount];
        double topEdge = inputs["top_contender_edge"];
        double spread = inputs["field_spread"];
        abilities[0] = topEdge;
        for (int i = 1; i < fieldCount; i++)
        {
            abilities[i] = -(i - 1) * spread;
        }

        return _wheelMath.ComputePlackettLuceWinProbabilities(abilities);
    }

    private Result<double[]> ComputeElectionsPlurality(int marketCount, IReadOnlyDictionary<string, double> inputs)
    {
        int count = Math.Max(2, marketCount);
        double leadShare = Math.Clamp(inputs["lead_poll_share_pct"] / 100.0, 0.02, 0.98);
        double remainder = 1.0 - leadShare;

        double[] priorAlphas = new double[count];
        double[] pollShares = new double[count];
        priorAlphas[0] = 2.0;
        pollShares[0] = leadShare;
        for (int i = 1; i < count; i++)
        {
            priorAlphas[i] = 2.0;
            pollShares[i] = remainder / (count - 1);
        }

        Result<DirichletPollPosteriorResult> posterior = _wheelMath.ComputeDirichletPollPosterior(
            priorAlphas,
            pollShares,
            rawSampleSize: inputs["sample_size"],
            weightCv: 0.25,
            clusterAndNsMultiplier: inputs["polling_error_mult"]);

        if (posterior.IsFailure)
        {
            return Result<double[]>.Failure(posterior.Error!);
        }

        return _wheelMath.ComputeDirichletPluralityWinProbabilities(
            posterior.Value.PosteriorAlphas,
            mcSamples: 5_000,
            seed: 42);
    }

    private Result<double[]> ComputeElectionsMultistate(IReadOnlyDictionary<string, double> inputs)
    {
        // 5 representative battleground states with correlated covariance matrix
        double leanLogit = inputs["swing_lean_pct"] / 25.0;
        double sigma = inputs["state_uncertainty_pct"] / 25.0;
        double rho = Math.Clamp(inputs["national_wave_corr"], 0.0, 0.90);

        double[] means = [leanLogit + 0.04, leanLogit + 0.01, leanLogit, leanLogit - 0.01, leanLogit - 0.03];
        double[] weights = [19.0, 16.0, 15.0, 11.0, 10.0];
        double[] cov = new double[25];
        double var = sigma * sigma;
        for (int r = 0; r < 5; r++)
        {
            for (int c = 0; c < 5; c++)
            {
                cov[(r * 5) + c] = r == c ? var : rho * var;
            }
        }

        Result<CorrelatedElectionResult> sim = _wheelMath.SimulateCorrelatedElection(
            means,
            cov,
            weights,
            majorityThreshold: 36.0,
            studentTDf: 5.0,
            numSimulations: 4_000,
            seed: 42);

        return sim.IsSuccess
            ? Result<double[]>.Success([sim.Value.MajorityWinProbability, 1.0 - sim.Value.MajorityWinProbability])
            : Result<double[]>.Failure(sim.Error!);
    }

    private Result<double[]> ComputeElectionsChoice(int marketCount, IReadOnlyDictionary<string, double> inputs)
    {
        int count = Math.Max(2, marketCount);
        double primary = inputs["primary_appeal"];
        double challenger = inputs["challenger_appeal"];
        double clarity = inputs["voter_clarity"];

        // 2 balanced electorate strata
        double[] utilities = new double[2 * count];
        for (int c = 0; c < count; c++)
        {
            double baseUtil = c == 0 ? primary : (c == 1 ? challenger : -0.25 * c);
            utilities[c] = clarity * (baseUtil + 0.10);
            utilities[count + c] = clarity * (baseUtil - 0.10);
        }

        return _wheelMath.ComputeMnlAggregateShares(utilities, [0.5, 0.5], 2, count);
    }

    private Result<double[]> ComputeMacroPolicyOrdered(int marketCount, IReadOnlyDictionary<string, double> inputs)
    {
        double hazard = Math.Clamp(inputs["move_chance_pct"] / 100.0, 0.01, 0.99);
        double lean = inputs["policy_lean"];
        double scale = inputs["meeting_uncertainty"];

        if (marketCount <= 2)
        {
            return _wheelMath.ComputeOrderedProbit(lean, scale, [0.0]);
        }

        int activeCutpointsCount = Math.Max(1, marketCount - 2);
        double[] cutpoints = new double[activeCutpointsCount];
        for (int i = 0; i < activeCutpointsCount; i++)
        {
            cutpoints[i] = -1.0 + (2.0 * (i + 1) / (activeCutpointsCount + 1));
        }

        int holdIndex = marketCount / 2;
        return _wheelMath.ComputeHamiltonJordaMpp(hazard, lean, scale, cutpoints, holdIndex);
    }

    private Result<double[]> ComputeMacroRangeLadder(
        List<ChildMarketDto> markets,
        IReadOnlyDictionary<string, double> inputs)
    {
        double mean = inputs["expected_release"];
        double spread = inputs["surprise_spread"];
        double skew = inputs["upside_skew"];

        double[] boundaries = ExtractOrSynthesizeBoundaries(markets, mean, spread);
        return Math.Abs(skew) < 1e-6
            ? _wheelMath.ComputeGaussianBrackets(mean, spread, boundaries)
            : _wheelMath.ComputeSkewNormalBrackets(mean, spread, skew, boundaries);
    }

    private Result<double[]> ComputeAssetsTerminalBrackets(
        List<ChildMarketDto> markets,
        IReadOnlyDictionary<string, double> inputs)
    {
        double spot = inputs["current_price"];
        double target = inputs["target_price"];
        double drift = inputs["annual_trend_pct"] / 100.0;
        double vol = inputs["annual_volatility_pct"] / 100.0;
        double horizon = Math.Max(1.0, inputs["days_to_expiry"]) / 365.0;

        double[] boundaries = ExtractOrSynthesizePositivePriceBoundaries(markets, spot, target);
        Result<double[]> brackets = _wheelMath.ComputeGbmTerminalBrackets(spot, drift, vol, horizon, boundaries);
        if (brackets.IsFailure)
        {
            return brackets;
        }

        // For single binary "Above target?" market, probability of finishing above the threshold is the upper tail
        if (markets.Count == 1 && brackets.Value.Length == 2)
        {
            return Result<double[]>.Success([brackets.Value[1], brackets.Value[0]]);
        }

        return brackets;
    }

    private Result<double[]> ComputeAssetsBarrierTouch(int marketCount, IReadOnlyDictionary<string, double> inputs)
    {
        double spot = inputs["current_price"];
        double barrier = inputs["barrier_price"];
        if (Math.Abs(barrier - spot) < 1e-6)
        {
            barrier = spot * 1.01;
        }

        double drift = inputs["annual_trend_pct"] / 100.0;
        double vol = inputs["annual_volatility_pct"] / 100.0;
        double horizon = Math.Max(1.0, inputs["days_to_expiry"]) / 365.0;

        if (marketCount == 3)
        {
            double dist = Math.Abs(barrier - spot);
            double upper = spot + dist;
            double lower = Math.Max(0.01, spot - dist);
            Result<DoubleBarrierResult> dbl = _wheelMath.ComputeDoubleBarrierFirstExit(spot, lower, upper, drift, vol, horizon);
            return dbl.IsSuccess
                ? Result<double[]>.Success([dbl.Value.ProbUpperFirst, dbl.Value.ProbLowerFirst, dbl.Value.ProbNeither])
                : Result<double[]>.Failure(dbl.Error!);
        }

        Result<double> touch = _wheelMath.ComputeSingleBarrierTouchProbability(spot, barrier, drift, vol, horizon);
        return touch.IsSuccess
            ? Result<double[]>.Success([touch.Value, 1.0 - touch.Value])
            : Result<double[]>.Failure(touch.Error!);
    }

    private Result<double[]> ComputeWeatherEnsemble(
        List<ChildMarketDto> markets,
        IReadOnlyDictionary<string, double> inputs)
    {
        double mean = inputs["forecast_mean_temp"];
        double spread = inputs["model_spread_temp"];
        int threshold = (int)Math.Round(inputs["threshold_temp"]);

        double[] ensemble = [mean - spread, mean - (0.35 * spread), mean + (0.35 * spread), mean + spread];
        int numThresholds = Math.Max(1, markets.Count - 1);
        int[] uppers = new int[numThresholds];
        for (int i = 0; i < numThresholds; i++)
        {
            uppers[i] = threshold + (i * 2) - (numThresholds / 2);
        }

        Result<EmosTemperatureResult> emos = _wheelMath.ComputeEmosTemperatureBrackets(
            ensemble,
            biasA: 0.0,
            spreadC: Math.Max(0.5, spread * 0.4),
            spreadD: 0.85,
            upperBoundsInclusive: uppers);

        if (emos.IsFailure)
        {
            return Result<double[]>.Failure(emos.Error!);
        }

        // Single binary "Temp above threshold?" maps to upper tail
        if (markets.Count == 1 && emos.Value.Probabilities.Length == 2)
        {
            return Result<double[]>.Success([emos.Value.Probabilities[1], emos.Value.Probabilities[0]]);
        }

        return Result<double[]>.Success(emos.Value.Probabilities);
    }

    private Result<double[]> ComputeCountsBrackets(
        List<ChildMarketDto> markets,
        IReadOnlyDictionary<string, double> inputs)
    {
        double expected = inputs["expected_count"];
        double dispersion = inputs["variability_factor"];
        uint baseThreshold = (uint)Math.Max(0, (int)Math.Round(inputs["threshold_count"]));

        int numThresholds = Math.Max(1, markets.Count - 1);
        uint[] uppers = new uint[numThresholds];
        for (int i = 0; i < numThresholds; i++)
        {
            uppers[i] = baseThreshold + (uint)i;
        }

        Result<double[]> probs = _wheelMath.ComputeNegbinCountBrackets(expected, dispersion, uppers);
        if (probs.IsFailure)
        {
            return probs;
        }

        if (markets.Count == 1 && probs.Value.Length == 2)
        {
            return Result<double[]>.Success([probs.Value[1], probs.Value[0]]);
        }

        return probs;
    }

    private Result<double[]> ComputeCountsDeadline(IReadOnlyDictionary<string, double> inputs)
    {
        double scale = inputs["typical_total_days"];
        double elapsed = inputs["elapsed_days"];
        double deadline = elapsed + Math.Max(1.0, inputs["remaining_days"]);
        double shape = inputs["momentum_shape"];

        Result<double> prob = _wheelMath.ComputeWeibullConditionalCompletion(scale, shape, elapsed, deadline);
        return prob.IsSuccess
            ? Result<double[]>.Success([prob.Value, 1.0 - prob.Value])
            : Result<double[]>.Failure(prob.Error!);
    }

    private Result<double[]> ComputeCountsCompetingRisks(int marketCount, IReadOnlyDictionary<string, double> inputs)
    {
        double lead = inputs["lead_milestone_days"];
        double rival = inputs["rival_milestone_days"];
        double deadline = inputs["deadline_days"];

        int k = Math.Max(2, marketCount - 1);
        double[] scales = new double[k];
        double[] shapes = new double[k];
        scales[0] = lead;
        shapes[0] = 1.15;
        for (int i = 1; i < k; i++)
        {
            scales[i] = rival + ((i - 1) * 8.0);
            shapes[i] = 1.10;
        }

        return _wheelMath.ComputeCompetingRisksCif(scales, shapes, deadline);
    }

    private (double[] ImpliedProbabilities, bool MarginAdjusted) ComputeMarketImpliedProbabilities(
        MarketEventDto marketEvent,
        List<ChildMarketDto> activeMarkets)
    {
        int n = activeMarkets.Count;
        if (n == 1)
        {
            ChildMarketDto c = activeMarkets[0];
            (FeeScheduleKind feeKind, double feeRate) = ResolveFeeSchedule(marketEvent.Venue, c);
            double yesBid = ClampQuote(c.YesBidBps / 10_000.0);
            double yesAsk = ClampQuote(c.YesAskBps / 10_000.0);
            double noBid = ClampQuote((c.NoBidBps > 0 ? c.NoBidBps : Math.Max(0, 10_000 - c.YesAskBps)) / 10_000.0);
            double noAsk = ClampQuote((c.NoAskBps > 0 ? c.NoAskBps : Math.Max(1, 10_000 - c.YesBidBps)) / 10_000.0);

            Result<ImpliedProbabilitiesResult> binary = _wheelMath.ExtractImpliedProbabilities(
                [yesBid, noBid],
                [yesAsk, noAsk],
                [feeRate, feeRate],
                feeKind,
                QuoteBasisKind.Mid,
                OverroundRemovalMethod.Shin);

            if (binary.IsSuccess)
            {
                return ([binary.Value.ImpliedProbabilities[0]], Math.Abs(binary.Value.Overround) > 0.005);
            }

            double mid = Math.Clamp((yesBid + yesAsk) * 0.5, 0.01, 0.99);
            return ([mid], false);
        }

        double[] bids = new double[n];
        double[] asks = new double[n];
        double[] fees = new double[n];
        (FeeScheduleKind groupFeeKind, double defaultRate) = ResolveFeeSchedule(marketEvent.Venue, activeMarkets[0]);

        for (int i = 0; i < n; i++)
        {
            bids[i] = ClampQuote(activeMarkets[i].YesBidBps / 10_000.0);
            asks[i] = ClampQuote(activeMarkets[i].YesAskBps / 10_000.0);
            (_, double r) = ResolveFeeSchedule(marketEvent.Venue, activeMarkets[i]);
            fees[i] = r > 0 ? r : defaultRate;
        }

        Result<ImpliedProbabilitiesResult> multi = _wheelMath.ExtractImpliedProbabilities(
            bids,
            asks,
            fees,
            groupFeeKind,
            QuoteBasisKind.Mid,
            OverroundRemovalMethod.Shin);

        if (multi.IsSuccess)
        {
            return (multi.Value.ImpliedProbabilities, Math.Abs(multi.Value.Overround) > 0.005);
        }

        double[] fallback = new double[n];
        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            fallback[i] = Math.Clamp((bids[i] + asks[i]) * 0.5, 0.01, 0.99);
            sum += fallback[i];
        }

        if (marketEvent.MutuallyExclusive && sum > 0.0)
        {
            for (int i = 0; i < n; i++)
            {
                fallback[i] /= sum;
            }
        }

        return (fallback, Math.Abs(sum - 1.0) > 0.005);
    }

    private static double[] AlignProbabilitiesToMarkets(double[] raw, int marketCount, bool mutuallyExclusive)
    {
        if (marketCount == 1)
        {
            return [Math.Clamp(raw[0], 0.001, 0.999)];
        }

        double[] aligned = new double[marketCount];
        for (int i = 0; i < marketCount; i++)
        {
            aligned[i] = i < raw.Length ? Math.Max(1e-4, raw[i]) : 1e-4;
        }

        if (mutuallyExclusive)
        {
            double sum = aligned.Sum();
            if (sum > 0.0)
            {
                for (int i = 0; i < marketCount; i++)
                {
                    aligned[i] /= sum;
                }
            }
        }

        return aligned;
    }

    private static double[] ExtractOrSynthesizeBoundaries(List<ChildMarketDto> markets, double mean, double spread)
    {
        List<double> parsed = markets
            .Select(m => m.CapStrike ?? m.FloorStrike)
            .Where(s => s.HasValue)
            .Select(s => (double)s!.Value)
            .Distinct()
            .OrderBy(v => v)
            .ToList();

        int needed = Math.Max(1, markets.Count - 1);
        if (parsed.Count == needed)
        {
            return parsed.ToArray();
        }

        double[] synthetic = new double[needed];
        double step = Math.Max(0.1, spread * 0.8);
        double start = mean - (step * (needed - 1) * 0.5);
        for (int i = 0; i < needed; i++)
        {
            synthetic[i] = start + (i * step);
        }

        return synthetic;
    }

    private static double[] ExtractOrSynthesizePositivePriceBoundaries(
        List<ChildMarketDto> markets,
        double spot,
        double target)
    {
        List<double> parsed = markets
            .Select(m => m.CapStrike ?? m.FloorStrike)
            .Where(s => s.HasValue && s.Value > 0m)
            .Select(s => (double)s!.Value)
            .Distinct()
            .OrderBy(v => v)
            .ToList();

        int needed = Math.Max(1, markets.Count - 1);
        if (parsed.Count == needed)
        {
            return parsed.ToArray();
        }

        if (needed == 1)
        {
            return [Math.Max(0.01, target)];
        }

        double[] synthetic = new double[needed];
        double step = Math.Max(0.01, spot * 0.04);
        double start = Math.Max(0.01, target - (step * (needed - 1) * 0.5));
        for (int i = 0; i < needed; i++)
        {
            synthetic[i] = start + (i * step);
        }

        return synthetic;
    }

    private static double ClampQuote(double q) => Math.Clamp(q, 0.005, 0.995);
}
