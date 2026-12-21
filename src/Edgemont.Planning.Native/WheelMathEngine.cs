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

/// <summary>
/// Stateless, thread-safe managed contract for the native C++23 Prediction-Market Probability &amp; Odds Engine (<c>libwheel_math</c>).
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

    /// <summary>Computes the strictly proper binary Brier score <c>(p - y)^2</c>.</summary>
    Result<double> ComputeBinaryBrierScore(double forecastProbability, bool outcomeOccurred);

    /// <summary>Computes Elo win probability for team A against team B.</summary>
    Result<double> ComputeEloWinProbability(double ratingA, double ratingB, double homeAdvantage = 0.0, double scale = 400.0);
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
    public Result<double> ComputeBinaryBrierScore(double forecastProbability, bool outcomeOccurred)
    {
        double brier = 0.0;
        int status = WheelMathNativeMethods.BrierBinary(forecastProbability, outcomeOccurred ? 1 : 0, &brier);
        return status == 0
            ? Result<double>.Success(brier)
            : Result<double>.Failure(MapStatus(status));
    }

    /// <inheritdoc />
    public Result<double> ComputeEloWinProbability(double ratingA, double ratingB, double homeAdvantage = 0.0, double scale = 400.0)
    {
        double prob = 0.0;
        int status = WheelMathNativeMethods.EloWinProbability(ratingA, ratingB, homeAdvantage, scale, &prob);
        return status == 0
            ? Result<double>.Success(prob)
            : Result<double>.Failure(MapStatus(status));
    }

    private static DomainError MapStatus(int status) => status switch
    {
        3 => DomainError.Validation("math.domain_error", "One or more forecast inputs were outside the valid range."),
        _ => DomainError.Validation("math.failed", "Unable to calculate forecast probabilities with the supplied values."),
    };
}
