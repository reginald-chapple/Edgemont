using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Domain;

/// <summary>
/// Solved allocation output for a single comparative <see cref="PlanPosture"/>.
/// </summary>
public sealed record SolvedPostureBundle(
    PostureComparisonDto Comparison,
    IReadOnlyList<PlanPickDto> Picks,
    Money TotalAllocated,
    GoalPaceStatus GoalPaceStatus,
    string GoalPaceSummary);

/// <summary>
/// Full three-posture output returned by <see cref="GoalPlanSolverBridge"/>.
/// </summary>
public sealed record GoalPlanSolveOutput(
    PlanPosture RecommendedPosture,
    IReadOnlyDictionary<PlanPosture, SolvedPostureBundle> Postures);

/// <summary>
/// Pure native-solver bridge translating screened <see cref="ScoredCandidateEvent"/>s into a
/// Rockafellar-Uryasev optimization problem on <see cref="IPlanningMathEngine"/> (<c>libgravity_planner</c>),
/// ranking all three comparative postures and assigning research priorities via the native information-value gate.
/// Designed to run on a thread-pool worker (<c>Task.Run</c>) so ASP.NET Core I/O threads never stall.
/// </summary>
public sealed class GoalPlanSolverBridge
{
    private const int MaxSolverCandidates = 12;
    private const int ScenarioCount = 64;
    private const double CvarAlpha = 0.90;

    private readonly IPlanningMathEngine _mathEngine;

    /// <summary>
    /// Initializes a new instance of <see cref="GoalPlanSolverBridge"/>.
    /// </summary>
    public GoalPlanSolverBridge(IPlanningMathEngine mathEngine)
    {
        ArgumentNullException.ThrowIfNull(mathEngine);
        _mathEngine = mathEngine;
    }

    /// <summary>
    /// Solves all three comparative planning postures (<see cref="PlanPosture.CautiousReserveFirst"/>,
    /// <see cref="PlanPosture.BalancedGoalPath"/>, <see cref="PlanPosture.ActivePace"/>) strictly within
    /// <paramref name="availableCash"/> (never touching Protected Reserve) and <paramref name="maxPerEvent"/>.
    /// </summary>
    public Result<GoalPlanSolveOutput> SolveAllPostures(
        PlanId planId,
        IReadOnlyList<ScoredCandidateEvent> candidates,
        Money availableCash,
        Money maxPerEvent,
        Money remainingGoal,
        RiskPosture strategyPosture)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (candidates.Count == 0)
        {
            return Result<GoalPlanSolveOutput>.Failure(
                DomainError.Validation("planning.no_candidates", "No eligible market events were available to plan."));
        }

        long availableDollars = availableCash.AmountMinor / 100L;
        long maxPerEventDollars = maxPerEvent.AmountMinor / 100L;
        if (availableDollars < 1L || maxPerEventDollars < 1L)
        {
            return Result<GoalPlanSolveOutput>.Failure(
                DomainError.Validation("planning.no_deployable_cash", "Available Cash must be at least $1.00 above Protected Reserve to build a plan."));
        }

        List<ScoredCandidateEvent> pool = candidates.Take(MaxSolverCandidates).ToList();
        int n = pool.Count;

        // Deterministic seed derived from candidate tickers + cash snapshot so repeated runs are reproducible.
        ulong seed = ComputeDeterministicSeed(pool, availableCash.AmountMinor);
        Result<double[]> normalsRes = _mathEngine.GenerateSobolNormals(ScenarioCount, n, seed);
        if (normalsRes.IsFailure)
        {
            return Result<GoalPlanSolveOutput>.Failure(normalsRes.Error!);
        }

        double[] sobolNormals = normalsRes.Value;
        double[] expectedUtility = new double[n];
        double[] scenarioLosses = new double[ScenarioCount * n];

        for (int k = 0; k < n; k++)
        {
            ScoredCandidateEvent cand = pool[k];
            // Direction-neutral expected return potential per dollar in [0.08, 0.24] scaled by liquidity/book quality.
            double expectedReturn = 0.08 + (0.16 * cand.LiquidityAndQualityScore);
            expectedUtility[k] = expectedReturn;

            // Volatility per dollar reflects spread & depth risk; mild cross-event correlation via shared factor z_{s,0}.
            double sigma = cand.HasZeroSlippageDepth ? 0.32 : 0.42;

            for (int s = 0; s < ScenarioCount; s++)
            {
                double zIdiosyncratic = sobolNormals[s * n + k];
                double zCommon = sobolNormals[s * n];
                double z = 0.25 * zCommon + 0.96824583655 * zIdiosyncratic;
                double lossPerDollar = Math.Clamp(0.18 + sigma * z - expectedReturn, -0.45, 1.0);
                scenarioLosses[s * n + k] = lossPerDollar;
            }
        }

        // Solve each of the 3 comparative postures.
        Dictionary<PlanPosture, (CvarMilpSolution Solution, long[] EnvelopesMinor, double Diversification)> rawSolved = [];
        PostureCandidateInput[] rankInputs = new PostureCandidateInput[3];

        for (int pIdx = 0; pIdx < PlanningEnumExtensions.AllPostures.Count; pIdx++)
        {
            PlanPosture posture = PlanningEnumExtensions.AllPostures[pIdx];
            (double deployFrac, double perEventFrac, double riskAversion) = GetPostureParameters(posture);

            long budgetCapDollars = Math.Clamp((long)Math.Floor(availableDollars * deployFrac), 1L, availableDollars);
            long perEventCapDollars = Math.Clamp((long)Math.Floor(maxPerEventDollars * perEventFrac), 1L, Math.Min(maxPerEventDollars, budgetCapDollars));

            (double[] ineqCoeffs, double[] ineqRhs, int numIneq) = BuildLinearConstraints(
                pool,
                budgetCapDollars,
                perEventCapDollars);

            double[] lb = new double[n];
            double[] ub = new double[n];
            CvarVariableKind[] kinds = new CvarVariableKind[n];
            for (int k = 0; k < n; k++)
            {
                lb[k] = 0.0;
                ub[k] = perEventCapDollars;
                kinds[k] = CvarVariableKind.Integral;
            }

            Result<CvarMilpSolution> solveRes = _mathEngine.SolveCvarMilp(new CvarMilpRequest(
                expectedUtility,
                lb,
                ub,
                kinds,
                ScenarioCount,
                scenarioLosses,
                CvarAlpha,
                riskAversion,
                null,
                numIneq,
                ineqCoeffs,
                ineqRhs,
                4096));

            long[] envelopesMinor;
            CvarMilpSolution sol;
            if (solveRes.IsSuccess && solveRes.Value.X.Any(v => v >= 0.5))
            {
                sol = solveRes.Value;
                envelopesMinor = ClampExactMinorEnvelopes(sol.X, availableCash.AmountMinor, maxPerEvent.AmountMinor, budgetCapDollars * 100L);
            }
            else
            {
                // Fallback deterministic whole-dollar allocation if strict risk aversion drives all x_k to 0.
                envelopesMinor = BuildMinimalSafeFallback(pool, availableCash.AmountMinor, maxPerEvent.AmountMinor, budgetCapDollars * 100L);
                double fallbackGain = 0.0;
                for (int k = 0; k < n; k++)
                {
                    fallbackGain += (envelopesMinor[k] / 100.0) * expectedUtility[k];
                }

                sol = new CvarMilpSolution(
                    envelopesMinor.Select(m => m / 100.0).ToArray(),
                    fallbackGain,
                    fallbackGain * 0.5,
                    fallbackGain * 0.8,
                    fallbackGain,
                    0,
                    true);
            }

            double diversification = ComputeDiversificationScore(pool, envelopesMinor);
            rawSolved[posture] = (sol, envelopesMinor, diversification);

            rankInputs[pIdx] = new PostureCandidateInput(
                (ulong)posture,
                Math.Max(0.0, sol.ExpectedUtility),
                Math.Max(0.0, sol.CvarAlpha),
                diversification,
                envelopesMinor.Any(m => m > 0));
        }

        (double wGain, double wDownside, double wDiv) = GetRankingWeights(strategyPosture);
        Result<(RankedPostureOutput[] Ranked, int RecommendedIndex)> rankRes =
            _mathEngine.RankPostures(rankInputs, wGain, wDownside, wDiv);

        PlanPosture recommendedPosture = rankRes.IsSuccess && rankRes.Value.RecommendedIndex is >= 0 and < 3
            ? (PlanPosture)rankInputs[rankRes.Value.RecommendedIndex].CandidateId
            : MapDefaultPosture(strategyPosture);

        // Compute per-candidate EVPI priority scores once using the native gate.
        double[] evpiScores = ComputePerCandidateEvpiScores(pool, scenarioLosses, expectedUtility);

        Dictionary<PlanPosture, SolvedPostureBundle> bundles = [];
        List<PostureComparisonDto> allComparisons = [];

        foreach (PlanPosture posture in PlanningEnumExtensions.AllPostures)
        {
            (CvarMilpSolution sol, long[] envelopesMinor, double diversification) = rawSolved[posture];
            long totalAllocMinor = envelopesMinor.Sum();
            long expectedMidMinor = Math.Max(0L, (long)Math.Round(sol.ExpectedUtility * 100.0));
            long gainLowMinor = Math.Max(0L, (long)Math.Round(expectedMidMinor * 0.65));
            long gainHighMinor = Math.Max(gainLowMinor, (long)Math.Round(expectedMidMinor * 1.45));
            long stressDownsideMinor = Math.Clamp((long)Math.Round(Math.Max(0.0, sol.CvarAlpha) * 100.0), 0L, totalAllocMinor);
            int pickCount = envelopesMinor.Count(m => m > 0);

            string summary = posture switch
            {
                PlanPosture.CautiousReserveFirst => $"Keeps extra free cash on hand while funding {pickCount} top-rated events.",
                PlanPosture.BalancedGoalPath => $"Balances steady progress and diversification across {pickCount} events.",
                PlanPosture.ActivePace => $"Deploys more available cash across {pickCount} events to accelerate toward your goal.",
                _ => $"Allocates across {pickCount} selected events.",
            };

            allComparisons.Add(new PostureComparisonDto(
                posture,
                posture == recommendedPosture,
                pickCount,
                new Money(totalAllocMinor, availableCash.Currency),
                new Money(gainLowMinor, availableCash.Currency),
                new Money(gainHighMinor, availableCash.Currency),
                new Money(stressDownsideMinor, availableCash.Currency),
                Math.Round(diversification, 2),
                summary));
        }

        foreach (PlanPosture posture in PlanningEnumExtensions.AllPostures)
        {
            (_, long[] envelopesMinor, _) = rawSolved[posture];
            PostureComparisonDto comp = allComparisons.First(c => c.Posture == posture);

            List<PlanPickDto> picks = BuildOrderedPicks(
                planId,
                pool,
                envelopesMinor,
                evpiScores,
                availableCash.Currency);

            (GoalPaceStatus paceStatus, string paceSummary) = EvaluateGoalPace(
                availableCash,
                comp.TotalAllocated,
                remainingGoal,
                comp.ExpectedGainLow,
                comp.ExpectedGainHigh);

            bundles[posture] = new SolvedPostureBundle(
                comp,
                picks,
                comp.TotalAllocated,
                paceStatus,
                paceSummary);
        }

        return Result<GoalPlanSolveOutput>.Success(new GoalPlanSolveOutput(recommendedPosture, bundles));
    }

    private double[] ComputePerCandidateEvpiScores(
        List<ScoredCandidateEvent> pool,
        double[] scenarioLosses,
        double[] expectedUtility)
    {
        int n = pool.Count;
        double[] scores = new double[n];
        double[] twoAltUtilities = new double[2 * ScenarioCount];

        for (int k = 0; k < n; k++)
        {
            for (int s = 0; s < ScenarioCount; s++)
            {
                // Alt 0: enter ($1 unit return = -loss); Alt 1: pass (0 utility)
                twoAltUtilities[s] = -scenarioLosses[s * n + k];
                twoAltUtilities[ScenarioCount + s] = 0.0;
            }

            Result<EvpiGateResult> gate = _mathEngine.EvaluateEvpiGate(twoAltUtilities, 2, ScenarioCount, 0.02);
            scores[k] = gate.IsSuccess ? gate.Value.Evpi : expectedUtility[k];
        }

        return scores;
    }

    private static List<PlanPickDto> BuildOrderedPicks(
        PlanId planId,
        List<ScoredCandidateEvent> pool,
        long[] envelopesMinor,
        double[] evpiScores,
        Currency currency)
    {
        List<(ScoredCandidateEvent Cand, long EnvelopeMinor, double PriorityScore)> selected = [];
        for (int k = 0; k < pool.Count; k++)
        {
            if (envelopesMinor[k] > 0)
            {
                selected.Add((pool[k], envelopesMinor[k], evpiScores[k]));
            }
        }

        List<PlanPickDto> picks = [];
        int rank = 1;
        foreach ((ScoredCandidateEvent cand, long envMinor, double priorityScore) in selected
                     .OrderByDescending(x => x.PriorityScore)
                     .ThenByDescending(x => x.EnvelopeMinor))
        {
            string priorityLabel = rank == 1 || priorityScore >= 0.14
                ? "High Priority Research"
                : rank <= 3
                    ? "Standard Research"
                    : "Quick Check";

            Money envelope = new(envMinor, currency);
            picks.Add(new PlanPickDto(
                PlanPickId.New(),
                planId,
                cand.Event.Id,
                cand.Event.NormalizedEventTicker,
                cand.Event.EventTicker,
                cand.Event.Title,
                cand.Event.Venue,
                cand.Event.EffectiveArchetype.ToDomainCategory(),
                cand.Event.EffectiveArchetype,
                cand.Event.SeriesTicker,
                cand.Event.EffectiveResolutionAt,
                envelope,
                envelope,
                rank,
                priorityLabel,
                cand.SelectionReason,
                PlanPickStatus.PendingPlaybook));

            rank++;
        }

        return picks;
    }

    private static (double[] Coeffs, double[] Rhs, int NumInequalities) BuildLinearConstraints(
        List<ScoredCandidateEvent> pool,
        long budgetCapDollars,
        long perEventCapDollars)
    {
        int n = pool.Count;
        List<double[]> rows = [];
        List<double> rhs = [];

        // Row 0: Total budget cap sum(x_k) <= budgetCapDollars
        double[] budgetRow = new double[n];
        Array.Fill(budgetRow, 1.0);
        rows.Add(budgetRow);
        rhs.Add(budgetCapDollars);

        // Category concentration caps when >= 2 categories exist
        IGrouping<DomainCategory, int>[] catGroups = Enumerable.Range(0, n)
            .GroupBy(i => pool[i].Event.EffectiveArchetype.ToDomainCategory())
            .ToArray();

        if (catGroups.Length >= 2)
        {
            double catCap = Math.Max(perEventCapDollars, Math.Ceiling(budgetCapDollars * 0.65));
            foreach (IGrouping<DomainCategory, int> group in catGroups)
            {
                if (group.Count() < 2)
                {
                    continue;
                }

                double[] row = new double[n];
                foreach (int idx in group)
                {
                    row[idx] = 1.0;
                }

                rows.Add(row);
                rhs.Add(catCap);
            }
        }

        // Series concentration caps when >= 2 distinct series exist and a series has >= 2 events
        IGrouping<string, int>[] seriesGroups = Enumerable.Range(0, n)
            .Where(i => !string.IsNullOrWhiteSpace(pool[i].Event.SeriesTicker))
            .GroupBy(i => pool[i].Event.SeriesTicker.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (seriesGroups.Length >= 2)
        {
            double seriesCap = Math.Max(perEventCapDollars, Math.Ceiling(budgetCapDollars * 0.50));
            foreach (IGrouping<string, int> group in seriesGroups)
            {
                if (group.Count() < 2)
                {
                    continue;
                }

                double[] row = new double[n];
                foreach (int idx in group)
                {
                    row[idx] = 1.0;
                }

                rows.Add(row);
                rhs.Add(seriesCap);
            }
        }

        int m = rows.Count;
        double[] flat = new double[m * n];
        for (int r = 0; r < m; r++)
        {
            Array.Copy(rows[r], 0, flat, r * n, n);
        }

        return (flat, rhs.ToArray(), m);
    }

    private static long[] ClampExactMinorEnvelopes(
        double[] solverX,
        long availableCashMinor,
        long maxPerEventMinor,
        long postureCapMinor)
    {
        int n = solverX.Length;
        long[] minor = new long[n];
        long hardBudgetMinor = Math.Min(availableCashMinor, postureCapMinor);
        long runningTotal = 0;

        foreach (int idx in Enumerable.Range(0, n).OrderByDescending(i => solverX[i]))
        {
            long dollars = Math.Max(0L, (long)Math.Floor(solverX[idx] + 1e-6));
            long candidateMinor = Math.Min(dollars * 100L, maxPerEventMinor);
            long remaining = hardBudgetMinor - runningTotal;
            long clamped = Math.Min(candidateMinor, remaining);

            // Keep whole-dollar envelopes >= $1.00
            clamped = (clamped / 100L) * 100L;
            if (clamped >= 100L)
            {
                minor[idx] = clamped;
                runningTotal += clamped;
            }
        }

        return minor;
    }

    private static long[] BuildMinimalSafeFallback(
        List<ScoredCandidateEvent> pool,
        long availableCashMinor,
        long maxPerEventMinor,
        long postureCapMinor)
    {
        long[] minor = new long[pool.Count];
        long remaining = Math.Min(availableCashMinor, postureCapMinor);
        for (int i = 0; i < pool.Count && remaining >= 100L; i++)
        {
            long alloc = Math.Min(maxPerEventMinor, remaining);
            alloc = (alloc / 100L) * 100L;
            if (alloc >= 100L)
            {
                minor[i] = alloc;
                remaining -= alloc;
            }
        }

        return minor;
    }

    private static double ComputeDiversificationScore(List<ScoredCandidateEvent> pool, long[] envelopesMinor)
    {
        long total = envelopesMinor.Sum();
        if (total <= 0)
        {
            return 0.0;
        }

        double hhi = 0.0;
        int distinctCategories = 0;
        HashSet<DomainCategory> cats = [];

        for (int i = 0; i < envelopesMinor.Length; i++)
        {
            if (envelopesMinor[i] <= 0)
            {
                continue;
            }

            double share = (double)envelopesMinor[i] / total;
            hhi += share * share;
            if (cats.Add(pool[i].Event.EffectiveArchetype.ToDomainCategory()))
            {
                distinctCategories++;
            }
        }

        double eventSpread = 1.0 - hhi;
        double categoryBonus = Math.Min(0.25, (distinctCategories - 1) * 0.125);
        return Math.Clamp(eventSpread + categoryBonus, 0.0, 1.0);
    }

    private static (GoalPaceStatus Status, string Summary) EvaluateGoalPace(
        Money availableCash,
        Money totalAllocated,
        Money remainingGoal,
        Money expectedGainLow,
        Money expectedGainHigh)
    {
        if (availableCash.AmountMinor < 100L || totalAllocated.AmountMinor <= 0L)
        {
            return (
                GoalPaceStatus.NoDeployableCash,
                "No free cash is currently available above your Protected Reserve. Add capital or release settled trades to build an active plan.");
        }

        if (remainingGoal.AmountMinor <= 0L)
        {
            return (
                GoalPaceStatus.OnTrack,
                "Your verified balance has already reached your financial goal. Any new plan is optional.");
        }

        if (expectedGainHigh.AmountMinor >= remainingGoal.AmountMinor)
        {
            return (
                GoalPaceStatus.OnTrack,
                $"This plan allocates {totalAllocated.FormatPlain()} of Available Cash with a projected gain range of {expectedGainLow.FormatPlain()}–{expectedGainHigh.FormatPlain()}, putting your {remainingGoal.FormatPlain()} remaining goal within reach.");
        }

        return (
            GoalPaceStatus.StepOneAdvisory,
            $"Honest check: deploying {totalAllocated.FormatPlain()} projects {expectedGainLow.FormatPlain()}–{expectedGainHigh.FormatPlain()} in this cycle against a {remainingGoal.FormatPlain()} remaining goal. Treat this plan as disciplined Step 1 while keeping your Protected Reserve intact.");
    }

    private static (double DeployFrac, double PerEventFrac, double RiskAversion) GetPostureParameters(PlanPosture posture) =>
        posture switch
        {
            PlanPosture.CautiousReserveFirst => (0.55, 0.80, 1.20),
            PlanPosture.BalancedGoalPath => (0.80, 1.00, 0.55),
            PlanPosture.ActivePace => (1.00, 1.00, 0.15),
            _ => (0.80, 1.00, 0.55),
        };

    private static (double WeightGain, double WeightDownside, double WeightDiversification) GetRankingWeights(RiskPosture posture) =>
        posture switch
        {
            RiskPosture.Conservative => (0.25, 0.50, 0.25),
            RiskPosture.Moderate => (0.45, 0.30, 0.25),
            RiskPosture.Aggressive => (0.65, 0.15, 0.20),
            _ => (0.45, 0.30, 0.25),
        };

    private static PlanPosture MapDefaultPosture(RiskPosture posture) => posture switch
    {
        RiskPosture.Conservative => PlanPosture.CautiousReserveFirst,
        RiskPosture.Moderate => PlanPosture.BalancedGoalPath,
        RiskPosture.Aggressive => PlanPosture.ActivePace,
        _ => PlanPosture.BalancedGoalPath,
    };

    private static ulong ComputeDeterministicSeed(List<ScoredCandidateEvent> pool, long cashMinor)
    {
        ulong hash = 14695981039346656037UL ^ (ulong)Math.Max(0L, cashMinor);
        foreach (ScoredCandidateEvent c in pool)
        {
            foreach (char ch in c.Event.NormalizedEventTicker)
            {
                hash ^= ch;
                hash *= 1099511628211UL;
            }
        }

        return hash == 0 ? 42UL : hash;
    }
}
