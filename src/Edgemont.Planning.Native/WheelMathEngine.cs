using Edgemont.SharedKernel;

namespace Edgemont.Planning.Native;

/// <summary>Exchange fee schedule model for quote friction stripping.</summary>
public enum FeeScheduleKind
{
    /// <summary>Zero execution fee.</summary>
    None = 0,

    /// <summary>Variance-scaled quadratic fee <c>theta * P * (1 - P)</c>.</summary>
    QuadraticVariance = 1,

    /// <summary>Flat percentage of notional spend <c>theta * P</c>.</summary>
    FlatNotional = 2,

    /// <summary>Percentage withheld from winning gross payout.</summary>
    GrossWinnings = 3,
}

/// <summary>Order-book reference price used to extract implied probabilities.</summary>
public enum QuoteBasisKind
{
    /// <summary>Midpoint of fee-adjusted bid and ask.</summary>
    Mid = 0,

    /// <summary>Fee-adjusted executable ask.</summary>
    ExecutableAsk = 1,

    /// <summary>Fee-adjusted executable bid.</summary>
    ExecutableBid = 2,
}

/// <summary>Multi-outcome overround removal algorithm.</summary>
public enum OverroundRemovalMethod
{
    /// <summary>Proportional normalization.</summary>
    Multiplicative = 0,

    /// <summary>Equal probability-point deduction.</summary>
    Additive = 1,

    /// <summary>Clarke power method.</summary>
    Power = 2,

    /// <summary>Shin insider-trading inversion.</summary>
    Shin = 3,
}

/// <summary>Logical payoff topology for combinatorial coherence checks.</summary>
public enum CoherenceTopologyKind
{
    /// <summary>Mutually exclusive, collectively exhaustive partition.</summary>
    MecePartition = 0,

    /// <summary>Ascending threshold strike ladder.</summary>
    AscendingStrikes = 1,
}

/// <summary>Fee-adjusted effective bid and ask pair.</summary>
/// <param name="EffectiveBid">Net bid after fee drag.</param>
/// <param name="EffectiveAsk">All-in entry ask including fees.</param>
public sealed record EffectiveQuote(double EffectiveBid, double EffectiveAsk);

/// <summary>Result of multi-outcome implied probability extraction.</summary>
/// <param name="ImpliedProbabilities">Simplex-normalized probabilities summing to 1.</param>
/// <param name="Overround">Raw book overround <c>Q - 1</c>.</param>
public sealed record ImpliedProbabilitiesResult(double[] ImpliedProbabilities, double Overround);

/// <summary>Multi-outcome uncertainty-penalized Kelly sizing result.</summary>
/// <param name="KellyFractions">Allocated bankroll fraction per outcome.</param>
/// <param name="EvPerDollar">Expected value per dollar staked per outcome.</param>
/// <param name="PenalizedEdge">Uncertainty-penalized edge per outcome.</param>
/// <param name="TotalAllocatedFraction">Sum of allocated fractions (<c>&lt;= fMax</c>).</param>
/// <param name="ExpectedRobustLogGrowth">Expected robust log-growth rate.</param>
/// <param name="Iterations">Optimizer iterations executed.</param>
public sealed record MultiOutcomeKellyResult(
    double[] KellyFractions,
    double[] EvPerDollar,
    double[] PenalizedEdge,
    double TotalAllocatedFraction,
    double ExpectedRobustLogGrowth,
    uint Iterations);

/// <summary>Three-way match outcome simplex (Home Win / Draw / Away Win).</summary>
/// <param name="ProbHomeWin">Probability of home win.</param>
/// <param name="ProbDraw">Probability of draw.</param>
/// <param name="ProbAwayWin">Probability of away win.</param>
public sealed record ThreeWayOutcomeResult(double ProbHomeWin, double ProbDraw, double ProbAwayWin);

/// <summary>Dirichlet-Multinomial conjugate poll update summary and posterior parameters.</summary>
/// <param name="EffectiveSampleSize">Variance-deflated effective sample size.</param>
/// <param name="PosteriorAlphas">Posterior Dirichlet concentration parameters.</param>
/// <param name="ExpectedShares">Posterior expected vote shares.</param>
/// <param name="MarginalStdDevs">Posterior marginal standard deviations.</param>
public sealed record DirichletPollPosteriorResult(
    double EffectiveSampleSize,
    double[] PosteriorAlphas,
    double[] ExpectedShares,
    double[] MarginalStdDevs);

/// <summary>Correlated multi-race election simulation summary.</summary>
/// <param name="MajorityWinProbability">Probability of reaching the electoral/seat majority threshold.</param>
/// <param name="ExpectedElectoralVotes">Expected electoral vote or seat total.</param>
/// <param name="StdDevElectoralVotes">Standard deviation of electoral vote or seat total.</param>
/// <param name="McStandardError">Monte Carlo standard error of the majority win probability.</param>
/// <param name="StateWinProbabilities">Per-state win probabilities.</param>
public sealed record CorrelatedElectionResult(
    double MajorityWinProbability,
    double ExpectedElectoralVotes,
    double StdDevElectoralVotes,
    double McStandardError,
    double[] StateWinProbabilities);

/// <summary>Three-way absorbing double-barrier first-exit probability simplex.</summary>
/// <param name="ProbUpperFirst">Probability of touching the upper barrier first.</param>
/// <param name="ProbLowerFirst">Probability of touching the lower barrier first.</param>
/// <param name="ProbNeither">Probability of touching neither barrier before horizon.</param>
public sealed record DoubleBarrierResult(double ProbUpperFirst, double ProbLowerFirst, double ProbNeither);

/// <summary>Calibrated EMOS temperature bracket forecast result.</summary>
/// <param name="Probabilities">Simplex bracket probabilities summing to 1.</param>
/// <param name="CalibratedMean">Bias-corrected ensemble mean.</param>
/// <param name="CalibratedStdDev">Calibrated forecast standard deviation.</param>
public sealed record EmosTemperatureResult(double[] Probabilities, double CalibratedMean, double CalibratedStdDev);

/// <summary>
/// Stateless, thread-safe managed contract for the native C++23 Prediction-Market Probability &amp; Odds Engine (<c>libwheel_math</c>).
/// Covers all 14 domain forecasting archetypes, simplex coherence, proper scoring rules, and market microstructure sizing.
/// </summary>
public interface IWheelMathEngine
{
    /// <summary>Returns semantic ABI version metadata for startup verification.</summary>
    (uint Major, uint Minor, uint Patch, uint BoostVersion) GetAbiVersion();

    /// <summary>Computes fee-adjusted effective bid and ask for a single binary quote.</summary>
    Result<EffectiveQuote> ComputeEffectiveBidAsk(double bid, double ask, double feeRate, FeeScheduleKind feeModel);

    /// <summary>Extracts simplex-coherent implied probabilities and raw overround from an <c>n</c>-outcome book.</summary>
    Result<ImpliedProbabilitiesResult> ExtractImpliedProbabilities(
        ReadOnlySpan<double> bids,
        ReadOnlySpan<double> asks,
        ReadOnlySpan<double> feeRates,
        FeeScheduleKind feeModel,
        QuoteBasisKind basis,
        OverroundRemovalMethod method,
        double simplexFloor = 1e-6);

    /// <summary>Computes the Baker-McHale analytical uncertainty shrinkage factor in <c>[0, 1]</c>.</summary>
    Result<double> ComputeBakerMcHaleShrinkage(double posteriorMean, double posteriorVariance, double netAsk);

    /// <summary>Optimizes uncertainty-penalized fractional multi-outcome Kelly allocations.</summary>
    Result<MultiOutcomeKellyResult> OptimizeMultiOutcomeKelly(
        ReadOnlySpan<double> bids,
        ReadOnlySpan<double> asks,
        ReadOnlySpan<double> feeRates,
        ReadOnlySpan<double> posteriorMean,
        ReadOnlySpan<double> posteriorVariance,
        FeeScheduleKind feeModel,
        double uncertaintyAversion,
        double kellyFraction,
        double maxTotalFraction);

    /// <summary>Normalizes strictly positive worths onto the probability simplex via Luce's choice axiom.</summary>
    Result<double[]> NormalizeLuce(ReadOnlySpan<double> worths);

    /// <summary>Maps unconstrained real logits onto the probability simplex via temperature-scaled softmax.</summary>
    Result<double[]> ComputeSoftmax(ReadOnlySpan<double> logits, double inverseTemperature = 1.0);

    /// <summary>Computes the strictly proper binary Brier score <c>(p - y)^2</c>.</summary>
    Result<double> ComputeBinaryBrierScore(double forecastProbability, bool outcomeOccurred);

    /// <summary>Computes Elo win probability for team A against team B with optional additive home advantage.</summary>
    Result<double> ComputeEloWinProbability(double ratingA, double ratingB, double homeAdvantage = 0.0, double scale = 400.0);

    /// <summary>Computes Pythagorean win expectation with optional Weibull translation shift.</summary>
    Result<double> ComputePythagoreanExpectation(double pointsFor, double pointsAgainst, double exponent, double weibullShift = 0.0);

    /// <summary>Computes Bill James Log5 head-to-head win probability.</summary>
    Result<double> ComputeLog5WinProbability(double probA, double probB, double homeWinRate = 0.5);

    /// <summary>Computes Glicko-1 pairwise win probability attenuated by combined rating deviation.</summary>
    Result<double> ComputeGlicko1WinProbability(double ratingA, double rdA, double ratingB, double rdB);

    /// <summary>Computes Plackett-Luce multi-competitor outright win probabilities from log-abilities.</summary>
    Result<double[]> ComputePlackettLuceWinProbabilities(ReadOnlySpan<double> logAbilities);

    /// <summary>Computes three-way Win/Draw/Loss probabilities via Bradley-Terry-Davidson.</summary>
    Result<ThreeWayOutcomeResult> ComputeBradleyTerryDavidson(
        double logStrengthHome,
        double logStrengthAway,
        double homeAdvantage,
        double tieParameter);

    /// <summary>Computes three-way Win/Draw/Loss probabilities via Dixon-Coles low-scoring Poisson.</summary>
    Result<ThreeWayOutcomeResult> ComputeDixonColesMatchProbabilities(double lambdaHome, double muAway, double rho);

    /// <summary>Computes three-way Win/Draw/Loss probabilities via exact Skellam margin distribution.</summary>
    Result<ThreeWayOutcomeResult> ComputeSkellamMatchProbabilities(double lambdaHome, double lambdaAway);

    /// <summary>Computes weighted aggregate vote shares from a multinomial logit utility matrix.</summary>
    Result<double[]> ComputeMnlAggregateShares(
        ReadOnlySpan<double> utilitiesFlat,
        ReadOnlySpan<double> voterWeights,
        int numVoters,
        int numCandidates);

    /// <summary>Computes a Kish-deflated conjugate Dirichlet-Multinomial poll posterior.</summary>
    Result<DirichletPollPosteriorResult> ComputeDirichletPollPosterior(
        ReadOnlySpan<double> priorAlphas,
        ReadOnlySpan<double> pollShares,
        double rawSampleSize,
        double weightCv = 0.25,
        double clusterAndNsMultiplier = 1.25);

    /// <summary>Computes plurality win probabilities under a Dirichlet posterior.</summary>
    Result<double[]> ComputeDirichletPluralityWinProbabilities(
        ReadOnlySpan<double> alphas,
        ulong mcSamples = 20_000,
        ulong seed = 42);

    /// <summary>Simulates correlated multi-state election seat/electoral-vote totals and majority win probability.</summary>
    Result<CorrelatedElectionResult> SimulateCorrelatedElection(
        ReadOnlySpan<double> stateLogitMeans,
        ReadOnlySpan<double> scaleMatrixFlat,
        ReadOnlySpan<double> electoralWeights,
        double majorityThreshold,
        double studentTDf = 5.0,
        ulong numSimulations = 10_000,
        ulong seed = 42);

    /// <summary>Evaluates Ordered Probit probabilities across discrete ordered policy buckets.</summary>
    Result<double[]> ComputeOrderedProbit(double latentIndex, double errorScale, ReadOnlySpan<double> cutpoints);

    /// <summary>Evaluates Hamilton-Jorda two-stage policy move probabilities with explicit hold index.</summary>
    Result<double[]> ComputeHamiltonJordaMpp(
        double moveHazard,
        double latentIndex,
        double errorScale,
        ReadOnlySpan<double> activeCutpoints,
        int holdIndex);

    /// <summary>Partitions a Gaussian forecast into contiguous range brackets.</summary>
    Result<double[]> ComputeGaussianBrackets(
        double mean,
        double stddev,
        ReadOnlySpan<double> boundaries,
        double boundaryShift = 0.0);

    /// <summary>Partitions a moment-matched Azzalini Skew-Normal forecast into contiguous range brackets.</summary>
    Result<double[]> ComputeSkewNormalBrackets(
        double targetMean,
        double targetStddev,
        double slantAlpha,
        ReadOnlySpan<double> boundaries,
        double boundaryShift = 0.0);

    /// <summary>Partitions a Location-Scale Student-t forecast into contiguous range brackets.</summary>
    Result<double[]> ComputeStudentTBrackets(
        double locationMu,
        double scaleS,
        double dfNu,
        ReadOnlySpan<double> boundaries,
        double boundaryShift = 0.0);

    /// <summary>Partitions physical-measure GBM terminal prices into contiguous price brackets.</summary>
    Result<double[]> ComputeGbmTerminalBrackets(
        double spot,
        double physicalDrift,
        double volatility,
        double horizonYears,
        ReadOnlySpan<double> boundaries);

    /// <summary>Partitions physical-measure Merton Jump-Diffusion terminal prices into contiguous brackets.</summary>
    Result<double[]> ComputeMertonJumpDiffusionBrackets(
        double spot,
        double physicalDrift,
        double volatility,
        double horizonYears,
        double jumpIntensity,
        double jumpMeanLog,
        double jumpVolLog,
        ReadOnlySpan<double> boundaries);

    /// <summary>Computes single-barrier hit-before-deadline touch probability.</summary>
    Result<double> ComputeSingleBarrierTouchProbability(
        double spot,
        double barrier,
        double physicalDrift,
        double volatility,
        double horizonYears,
        uint monitoringSteps = 0);

    /// <summary>Computes three-way absorbing double-barrier first-exit probabilities.</summary>
    Result<DoubleBarrierResult> ComputeDoubleBarrierFirstExit(
        double spot,
        double lowerBarrier,
        double upperBarrier,
        double physicalDrift,
        double volatility,
        double horizonYears,
        uint monitoringSteps = 0);

    /// <summary>Computes EMOS calibrated temperature bracket probabilities from ensemble forecasts.</summary>
    Result<EmosTemperatureResult> ComputeEmosTemperatureBrackets(
        ReadOnlySpan<double> ensembleForecasts,
        double biasA,
        double spreadC,
        double spreadD,
        ReadOnlySpan<int> upperBoundsInclusive);

    /// <summary>Partitions a Generalized Extreme Value distribution into contiguous brackets.</summary>
    Result<double[]> ComputeGevBrackets(
        double locationMu,
        double scaleSigma,
        double shapeXi,
        ReadOnlySpan<double> boundaries);

    /// <summary>Partitions an inhomogeneous Poisson event count into integer brackets.</summary>
    Result<double[]> ComputePoissonCountBrackets(double integratedRate, ReadOnlySpan<uint> upperBoundsInclusive);

    /// <summary>Partitions an overdispersed Negative Binomial event count into integer brackets.</summary>
    Result<double[]> ComputeNegbinCountBrackets(
        double mean,
        double dispersionR,
        ReadOnlySpan<uint> upperBoundsInclusive);

    /// <summary>Computes conditional Weibull milestone completion probability before a deadline.</summary>
    Result<double> ComputeWeibullConditionalCompletion(
        double scaleLambda,
        double shapeK,
        double elapsedT0,
        double deadlineT);

    /// <summary>Computes K-way competing-risks cumulative incidence probabilities plus none-before-deadline.</summary>
    Result<double[]> ComputeCompetingRisksCif(
        ReadOnlySpan<double> scalesLambda,
        ReadOnlySpan<double> shapesK,
        double deadlineT);
}

/// <summary>
/// Thread-safe, stateless <see cref="IWheelMathEngine"/> backed by <c>libwheel_math</c> via <c>[LibraryImport]</c>.
/// </summary>
public sealed unsafe class NativeWheelMathEngine : IWheelMathEngine
{
    /// <inheritdoc />
    public (uint Major, uint Minor, uint Patch, uint BoostVersion) GetAbiVersion()
    {
        WheelMathNativeMethods.WheelAbiVersion ver = default;
        int status = WheelMathNativeMethods.GetAbiVersion(&ver);
        if (status != 0)
        {
            throw new InvalidOperationException($"Failed to query wheel_math ABI version (status={status}).");
        }

        return (ver.Major, ver.Minor, ver.Patch, ver.BoostVersion);
    }

    /// <inheritdoc />
    public Result<EffectiveQuote> ComputeEffectiveBidAsk(double bid, double ask, double feeRate, FeeScheduleKind feeModel)
    {
        WheelMathNativeMethods.WheelEffectiveQuote quote = default;
        int status = WheelMathNativeMethods.EffectiveBidAsk(bid, ask, feeRate, (int)feeModel, &quote);
        return status == 0
            ? Result<EffectiveQuote>.Success(new EffectiveQuote(quote.EffectiveBid, quote.EffectiveAsk))
            : Result<EffectiveQuote>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<ImpliedProbabilitiesResult> ExtractImpliedProbabilities(
        ReadOnlySpan<double> bids,
        ReadOnlySpan<double> asks,
        ReadOnlySpan<double> feeRates,
        FeeScheduleKind feeModel,
        QuoteBasisKind basis,
        OverroundRemovalMethod method,
        double simplexFloor = 1e-6)
    {
        int n = bids.Length;
        if (n < 2 || asks.Length != n || feeRates.Length != n)
        {
            return Result<ImpliedProbabilitiesResult>.Failure(
                DomainError.Validation("odds.dimensions", "At least two matching outcome quotes are required."));
        }

        double[] implied = new double[n];
        double overround = 0.0;

        using AlignedScratchBuffer scratchBuf = new((nuint)(2 * n * sizeof(double)));
        double* scratchPtr = (double*)scratchBuf.Data;

        fixed (double* bPtr = bids)
        fixed (double* aPtr = asks)
        fixed (double* fPtr = feeRates)
        fixed (double* outPtr = implied)
        {
            int status = WheelMathNativeMethods.ExtractImpliedProbabilities(
                bPtr,
                aPtr,
                fPtr,
                (nuint)n,
                (int)feeModel,
                (int)basis,
                (int)method,
                simplexFloor,
                outPtr,
                &overround,
                scratchPtr,
                (nuint)(2 * n));

            if (status != 0)
            {
                return Result<ImpliedProbabilitiesResult>.Failure(MapStatus(status));
            }
        }

        return Result<ImpliedProbabilitiesResult>.Success(new ImpliedProbabilitiesResult(implied, overround));
    }

    /// <inheritdoc />
    public Result<double> ComputeBakerMcHaleShrinkage(double posteriorMean, double posteriorVariance, double netAsk)
    {
        double result = 0.0;
        int status = WheelMathNativeMethods.BakerMcHaleShrinkage(posteriorMean, posteriorVariance, netAsk, &result);
        return status == 0
            ? Result<double>.Success(result)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<MultiOutcomeKellyResult> OptimizeMultiOutcomeKelly(
        ReadOnlySpan<double> bids,
        ReadOnlySpan<double> asks,
        ReadOnlySpan<double> feeRates,
        ReadOnlySpan<double> posteriorMean,
        ReadOnlySpan<double> posteriorVariance,
        FeeScheduleKind feeModel,
        double uncertaintyAversion,
        double kellyFraction,
        double maxTotalFraction)
    {
        int n = bids.Length;
        if (n < 2 || asks.Length != n || feeRates.Length != n || posteriorMean.Length != n || posteriorVariance.Length != n)
        {
            return Result<MultiOutcomeKellyResult>.Failure(
                DomainError.Validation("odds.kelly_dimensions", "Outcome arrays must have matching lengths (>= 2)."));
        }

        WheelMathNativeMethods.WheelKellyConfig cfg = new()
        {
            UncertaintyAversion = uncertaintyAversion,
            KellyFraction = kellyFraction,
            FMax = maxTotalFraction,
            Tol = 1e-11,
            MaxIter = 300,
            Reserved = 0,
        };

        double[] kelly = new double[n];
        double[] ev = new double[n];
        double[] edge = new double[n];
        WheelMathNativeMethods.WheelKellyReport report = default;

        using AlignedScratchBuffer scratchBuf = new((nuint)(7 * n * sizeof(double)));
        double* scratchPtr = (double*)scratchBuf.Data;

        fixed (double* bPtr = bids)
        fixed (double* aPtr = asks)
        fixed (double* fPtr = feeRates)
        fixed (double* pPtr = posteriorMean)
        fixed (double* vPtr = posteriorVariance)
        fixed (double* kPtr = kelly)
        fixed (double* evPtr = ev)
        fixed (double* edgePtr = edge)
        {
            int status = WheelMathNativeMethods.OptimizeMultiOutcomeKelly(
                bPtr,
                aPtr,
                fPtr,
                pPtr,
                vPtr,
                (nuint)n,
                (int)feeModel,
                &cfg,
                kPtr,
                evPtr,
                edgePtr,
                &report,
                scratchPtr,
                (nuint)(7 * n));

            if (status != 0)
            {
                return Result<MultiOutcomeKellyResult>.Failure(MapStatus(status));
            }
        }

        return Result<MultiOutcomeKellyResult>.Success(new MultiOutcomeKellyResult(
            kelly,
            ev,
            edge,
            report.TotalAllocatedFraction,
            report.ExpectedRobustLogGrowth,
            report.Iterations));
    }

    /// <inheritdoc />
    public Result<double[]> NormalizeLuce(ReadOnlySpan<double> worths)
    {
        if (worths.Length < 2)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.luce_dimensions", "At least two positive weights are required."));
        }

        double[] probs = new double[worths.Length];
        fixed (double* wPtr = worths)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.LuceNormalize(wPtr, (nuint)worths.Length, oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeSoftmax(ReadOnlySpan<double> logits, double inverseTemperature = 1.0)
    {
        if (logits.Length < 2)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.softmax_dimensions", "At least two scores are required."));
        }

        double[] probs = new double[logits.Length];
        double lse = 0.0;
        fixed (double* lPtr = logits)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.Softmax(lPtr, (nuint)logits.Length, inverseTemperature, oPtr, &lse);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double> ComputeBinaryBrierScore(double forecastProbability, bool outcomeOccurred)
    {
        double prob = forecastProbability;
        double outcome = outcomeOccurred ? 1.0 : 0.0;
        double brier = 0.0;
        int status = WheelMathNativeMethods.BrierBinary(&prob, &outcome, 1, &brier);
        return status == 0
            ? Result<double>.Success(brier)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double> ComputeEloWinProbability(double ratingA, double ratingB, double homeAdvantage = 0.0, double scale = 400.0)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.EloWinProbability(ratingA + homeAdvantage, ratingB, scale, &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double> ComputePythagoreanExpectation(double pointsFor, double pointsAgainst, double exponent, double weibullShift = 0.0)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.PythagoreanExpectation(pointsFor, pointsAgainst, exponent, weibullShift, &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double> ComputeLog5WinProbability(double probA, double probB, double homeWinRate = 0.5)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.Log5(probA, probB, homeWinRate, &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double> ComputeGlicko1WinProbability(double ratingA, double rdA, double ratingB, double rdB)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.Glicko1WinProbability(ratingA, rdA, ratingB, rdB, &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double[]> ComputePlackettLuceWinProbabilities(ReadOnlySpan<double> logAbilities)
    {
        if (logAbilities.Length < 2)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.pl_dimensions", "At least two competitors are required."));
        }

        double[] probs = new double[logAbilities.Length];
        fixed (double* aPtr = logAbilities)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.PlackettLuceWinProbs(aPtr, (nuint)logAbilities.Length, oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<ThreeWayOutcomeResult> ComputeBradleyTerryDavidson(
        double logStrengthHome,
        double logStrengthAway,
        double homeAdvantage,
        double tieParameter)
    {
        WheelMathNativeMethods.WheelBtdResult res = default;
        int status = WheelMathNativeMethods.BradleyTerryDavidson(
            logStrengthHome,
            logStrengthAway,
            homeAdvantage,
            tieParameter,
            &res);
        return status == 0
            ? Result<ThreeWayOutcomeResult>.Success(new ThreeWayOutcomeResult(res.ProbHomeWin, res.ProbDraw, res.ProbAwayWin))
            : Result<ThreeWayOutcomeResult>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<ThreeWayOutcomeResult> ComputeDixonColesMatchProbabilities(double lambdaHome, double muAway, double rho)
    {
        WheelMathNativeMethods.WheelThreeWayResult res = default;
        int status = WheelMathNativeMethods.DixonColesMatchProbs(lambdaHome, muAway, rho, &res);
        return status == 0
            ? Result<ThreeWayOutcomeResult>.Success(new ThreeWayOutcomeResult(res.ProbHomeWin, res.ProbDraw, res.ProbAwayWin))
            : Result<ThreeWayOutcomeResult>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<ThreeWayOutcomeResult> ComputeSkellamMatchProbabilities(double lambdaHome, double lambdaAway)
    {
        WheelMathNativeMethods.WheelThreeWayResult res = default;
        int status = WheelMathNativeMethods.SkellamMatchProbs(lambdaHome, lambdaAway, &res);
        return status == 0
            ? Result<ThreeWayOutcomeResult>.Success(new ThreeWayOutcomeResult(res.ProbHomeWin, res.ProbDraw, res.ProbAwayWin))
            : Result<ThreeWayOutcomeResult>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double[]> ComputeMnlAggregateShares(
        ReadOnlySpan<double> utilitiesFlat,
        ReadOnlySpan<double> voterWeights,
        int numVoters,
        int numCandidates)
    {
        if (numVoters < 1 || numCandidates < 2 || voterWeights.Length != numVoters || utilitiesFlat.Length != numVoters * numCandidates)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.mnl_dimensions", "Voter utility matrix dimensions do not match voter and candidate counts."));
        }

        double[] shares = new double[numCandidates];
        fixed (double* uPtr = utilitiesFlat)
        fixed (double* wPtr = voterWeights)
        fixed (double* oPtr = shares)
        {
            int status = WheelMathNativeMethods.MnlAggregateShares(
                uPtr,
                wPtr,
                (nuint)numVoters,
                (nuint)numCandidates,
                oPtr);
            return status == 0 ? Result<double[]>.Success(shares) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<DirichletPollPosteriorResult> ComputeDirichletPollPosterior(
        ReadOnlySpan<double> priorAlphas,
        ReadOnlySpan<double> pollShares,
        double rawSampleSize,
        double weightCv = 0.25,
        double clusterAndNsMultiplier = 1.25)
    {
        int n = priorAlphas.Length;
        if (n < 2 || pollShares.Length != n)
        {
            return Result<DirichletPollPosteriorResult>.Failure(
                DomainError.Validation("math.dirichlet_dimensions", "At least two matching candidate poll shares are required."));
        }

        WheelMathNativeMethods.WheelDirichletPollSummary summary = default;
        double[] postAlphas = new double[n];
        double[] expShares = new double[n];
        double[] sds = new double[n];

        fixed (double* pPtr = priorAlphas)
        fixed (double* sPtr = pollShares)
        fixed (double* aPtr = postAlphas)
        fixed (double* ePtr = expShares)
        fixed (double* sdPtr = sds)
        {
            int status = WheelMathNativeMethods.DirichletPollPosterior(
                pPtr,
                sPtr,
                (nuint)n,
                rawSampleSize,
                weightCv,
                clusterAndNsMultiplier,
                &summary,
                aPtr,
                ePtr,
                sdPtr);
            if (status != 0)
            {
                return Result<DirichletPollPosteriorResult>.Failure(MapStatus(status));
            }
        }

        return Result<DirichletPollPosteriorResult>.Success(new DirichletPollPosteriorResult(
            summary.EffectiveSampleSize,
            postAlphas,
            expShares,
            sds));
    }

    /// <inheritdoc />
    public Result<double[]> ComputeDirichletPluralityWinProbabilities(
        ReadOnlySpan<double> alphas,
        ulong mcSamples = 20_000,
        ulong seed = 42)
    {
        if (alphas.Length < 2)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.dirichlet_win_dimensions", "At least two candidates are required."));
        }

        double[] probs = new double[alphas.Length];
        fixed (double* aPtr = alphas)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.DirichletPluralityWinProbs(
                aPtr,
                (nuint)alphas.Length,
                mcSamples,
                seed,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<CorrelatedElectionResult> SimulateCorrelatedElection(
        ReadOnlySpan<double> stateLogitMeans,
        ReadOnlySpan<double> scaleMatrixFlat,
        ReadOnlySpan<double> electoralWeights,
        double majorityThreshold,
        double studentTDf = 5.0,
        ulong numSimulations = 10_000,
        ulong seed = 42)
    {
        int s = stateLogitMeans.Length;
        if (s < 1 || electoralWeights.Length != s || scaleMatrixFlat.Length != s * s)
        {
            return Result<CorrelatedElectionResult>.Failure(
                DomainError.Validation("math.election_sim_dimensions", "State arrays and covariance matrix dimensions must match."));
        }

        WheelMathNativeMethods.WheelMultiRaceSimResult simRes = default;
        double[] stateProbs = new double[s];

        fixed (double* mPtr = stateLogitMeans)
        fixed (double* covPtr = scaleMatrixFlat)
        fixed (double* wPtr = electoralWeights)
        fixed (double* spPtr = stateProbs)
        {
            int status = WheelMathNativeMethods.SimulateCorrelatedElection(
                mPtr,
                covPtr,
                wPtr,
                (nuint)s,
                majorityThreshold,
                studentTDf,
                numSimulations,
                seed,
                &simRes,
                spPtr);
            if (status != 0)
            {
                return Result<CorrelatedElectionResult>.Failure(MapStatus(status));
            }
        }

        return Result<CorrelatedElectionResult>.Success(new CorrelatedElectionResult(
            simRes.MajorityWinProb,
            simRes.ExpectedElectoralVotes,
            simRes.StddevElectoralVotes,
            simRes.McStandardError,
            stateProbs));
    }

    /// <inheritdoc />
    public Result<double[]> ComputeOrderedProbit(double latentIndex, double errorScale, ReadOnlySpan<double> cutpoints)
    {
        if (cutpoints.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.ordered_probit_cutpoints", "At least one cutpoint is required."));
        }

        double[] probs = new double[cutpoints.Length + 1];
        fixed (double* cPtr = cutpoints)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.OrderedProbit(
                latentIndex,
                errorScale,
                cPtr,
                (nuint)cutpoints.Length,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeHamiltonJordaMpp(
        double moveHazard,
        double latentIndex,
        double errorScale,
        ReadOnlySpan<double> activeCutpoints,
        int holdIndex)
    {
        if (activeCutpoints.Length < 1 || holdIndex < 0 || holdIndex > activeCutpoints.Length + 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.hj_mpp_args", "Invalid active cutpoints or hold index."));
        }

        double[] probs = new double[activeCutpoints.Length + 2];
        fixed (double* cPtr = activeCutpoints)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.HamiltonJordaMpp(
                moveHazard,
                latentIndex,
                errorScale,
                cPtr,
                (nuint)activeCutpoints.Length,
                (nuint)holdIndex,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeGaussianBrackets(
        double mean,
        double stddev,
        ReadOnlySpan<double> boundaries,
        double boundaryShift = 0.0)
    {
        if (boundaries.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.gaussian_brackets", "At least one interior boundary is required."));
        }

        double[] probs = new double[boundaries.Length + 1];
        fixed (double* bPtr = boundaries)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.GaussianBrackets(
                mean,
                stddev,
                bPtr,
                (nuint)boundaries.Length,
                boundaryShift,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeSkewNormalBrackets(
        double targetMean,
        double targetStddev,
        double slantAlpha,
        ReadOnlySpan<double> boundaries,
        double boundaryShift = 0.0)
    {
        if (boundaries.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.skew_normal_brackets", "At least one interior boundary is required."));
        }

        double xi = 0.0;
        double omega = 0.0;
        int mmStatus = WheelMathNativeMethods.SkewNormalMomentMatch(targetMean, targetStddev, slantAlpha, &xi, &omega);
        if (mmStatus != 0)
        {
            return Result<double[]>.Failure(MapStatus(mmStatus));
        }

        double[] probs = new double[boundaries.Length + 1];
        fixed (double* bPtr = boundaries)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.SkewNormalBrackets(
                xi,
                omega,
                slantAlpha,
                bPtr,
                (nuint)boundaries.Length,
                boundaryShift,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeStudentTBrackets(
        double locationMu,
        double scaleS,
        double dfNu,
        ReadOnlySpan<double> boundaries,
        double boundaryShift = 0.0)
    {
        if (boundaries.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.student_t_brackets", "At least one interior boundary is required."));
        }

        double[] probs = new double[boundaries.Length + 1];
        fixed (double* bPtr = boundaries)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.StudentTBrackets(
                locationMu,
                scaleS,
                dfNu,
                bPtr,
                (nuint)boundaries.Length,
                boundaryShift,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeGbmTerminalBrackets(
        double spot,
        double physicalDrift,
        double volatility,
        double horizonYears,
        ReadOnlySpan<double> boundaries)
    {
        if (boundaries.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.gbm_brackets", "At least one positive price boundary is required."));
        }

        double[] probs = new double[boundaries.Length + 1];
        fixed (double* bPtr = boundaries)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.GbmTerminalBrackets(
                spot,
                physicalDrift,
                volatility,
                horizonYears,
                bPtr,
                (nuint)boundaries.Length,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeMertonJumpDiffusionBrackets(
        double spot,
        double physicalDrift,
        double volatility,
        double horizonYears,
        double jumpIntensity,
        double jumpMeanLog,
        double jumpVolLog,
        ReadOnlySpan<double> boundaries)
    {
        if (boundaries.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.mjd_brackets", "At least one positive price boundary is required."));
        }

        double[] probs = new double[boundaries.Length + 1];
        WheelMathNativeMethods.WheelMjdCumulants cumulants = default;
        fixed (double* bPtr = boundaries)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.MertonJumpDiffusionBrackets(
                spot,
                physicalDrift,
                volatility,
                horizonYears,
                jumpIntensity,
                jumpMeanLog,
                jumpVolLog,
                bPtr,
                (nuint)boundaries.Length,
                oPtr,
                &cumulants);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double> ComputeSingleBarrierTouchProbability(
        double spot,
        double barrier,
        double physicalDrift,
        double volatility,
        double horizonYears,
        uint monitoringSteps = 0)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.SingleBarrierTouchProb(
            spot,
            barrier,
            physicalDrift,
            volatility,
            horizonYears,
            monitoringSteps,
            &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<DoubleBarrierResult> ComputeDoubleBarrierFirstExit(
        double spot,
        double lowerBarrier,
        double upperBarrier,
        double physicalDrift,
        double volatility,
        double horizonYears,
        uint monitoringSteps = 0)
    {
        WheelMathNativeMethods.WheelDoubleBarrierResult res = default;
        int status = WheelMathNativeMethods.DoubleBarrierFirstExit(
            spot,
            lowerBarrier,
            upperBarrier,
            physicalDrift,
            volatility,
            horizonYears,
            monitoringSteps,
            &res);
        return status == 0
            ? Result<DoubleBarrierResult>.Success(new DoubleBarrierResult(res.ProbUpperFirst, res.ProbLowerFirst, res.ProbNeither))
            : Result<DoubleBarrierResult>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<EmosTemperatureResult> ComputeEmosTemperatureBrackets(
        ReadOnlySpan<double> ensembleForecasts,
        double biasA,
        double spreadC,
        double spreadD,
        ReadOnlySpan<int> upperBoundsInclusive)
    {
        if (ensembleForecasts.Length < 1 || upperBoundsInclusive.Length < 1)
        {
            return Result<EmosTemperatureResult>.Failure(
                DomainError.Validation("math.emos_args", "At least one ensemble forecast and one temperature threshold are required."));
        }

        double[] probs = new double[upperBoundsInclusive.Length + 1];
        double mean = 0.0;
        double stddev = 0.0;
        fixed (double* fPtr = ensembleForecasts)
        fixed (int* uPtr = upperBoundsInclusive)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.EmosTemperatureBrackets(
                fPtr,
                null,
                (nuint)ensembleForecasts.Length,
                biasA,
                spreadC,
                spreadD,
                uPtr,
                (nuint)upperBoundsInclusive.Length,
                oPtr,
                &mean,
                &stddev);
            return status == 0
                ? Result<EmosTemperatureResult>.Success(new EmosTemperatureResult(probs, mean, stddev))
                : Result<EmosTemperatureResult>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeGevBrackets(
        double locationMu,
        double scaleSigma,
        double shapeXi,
        ReadOnlySpan<double> boundaries)
    {
        if (boundaries.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.gev_brackets", "At least one boundary is required."));
        }

        double[] probs = new double[boundaries.Length + 1];
        fixed (double* bPtr = boundaries)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.GevBrackets(
                locationMu,
                scaleSigma,
                shapeXi,
                bPtr,
                (nuint)boundaries.Length,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputePoissonCountBrackets(double integratedRate, ReadOnlySpan<uint> upperBoundsInclusive)
    {
        if (upperBoundsInclusive.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.poisson_brackets", "At least one integer count threshold is required."));
        }

        double[] probs = new double[upperBoundsInclusive.Length + 1];
        fixed (uint* uPtr = upperBoundsInclusive)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.PoissonCountBrackets(
                integratedRate,
                uPtr,
                (nuint)upperBoundsInclusive.Length,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double[]> ComputeNegbinCountBrackets(
        double mean,
        double dispersionR,
        ReadOnlySpan<uint> upperBoundsInclusive)
    {
        if (upperBoundsInclusive.Length < 1)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.negbin_brackets", "At least one integer count threshold is required."));
        }

        double[] probs = new double[upperBoundsInclusive.Length + 1];
        fixed (uint* uPtr = upperBoundsInclusive)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.NegbinCountBrackets(
                mean,
                dispersionR,
                uPtr,
                (nuint)upperBoundsInclusive.Length,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    /// <inheritdoc />
    public Result<double> ComputeWeibullConditionalCompletion(
        double scaleLambda,
        double shapeK,
        double elapsedT0,
        double deadlineT)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.WeibullConditionalCompletion(
            scaleLambda,
            shapeK,
            elapsedT0,
            deadlineT,
            &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double[]> ComputeCompetingRisksCif(
        ReadOnlySpan<double> scalesLambda,
        ReadOnlySpan<double> shapesK,
        double deadlineT)
    {
        if (scalesLambda.Length < 1 || shapesK.Length != scalesLambda.Length)
        {
            return Result<double[]>.Failure(
                DomainError.Validation("math.competing_risks_args", "Matching milestone scales and shapes are required."));
        }

        double[] probs = new double[scalesLambda.Length + 1];
        fixed (double* lPtr = scalesLambda)
        fixed (double* kPtr = shapesK)
        fixed (double* oPtr = probs)
        {
            int status = WheelMathNativeMethods.CompetingRisksCif(
                lPtr,
                kPtr,
                (nuint)scalesLambda.Length,
                deadlineT,
                oPtr);
            return status == 0 ? Result<double[]>.Success(probs) : Result<double[]>.Failure(MapStatus(status));
        }
    }

    private static DomainError MapStatus(int status) => status switch
    {
        3 => DomainError.Validation("math.domain_error", "One or more forecast inputs were outside the valid range."),
        _ => DomainError.Validation("math.failed", "Unable to calculate forecast probabilities with the supplied values."),
    };
}
