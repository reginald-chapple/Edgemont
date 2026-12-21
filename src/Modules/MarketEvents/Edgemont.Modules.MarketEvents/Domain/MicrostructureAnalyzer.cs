using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Domain;

/// <summary>
/// Computes pre-plan market microstructure diagnostics (raw overround, fee-adjusted spread drag,
/// implied probabilities, and coherence flag) by invoking <see cref="IWheelMathEngine"/>.
/// </summary>
public sealed class MicrostructureAnalyzer
{
    private const double DefaultKalshiQuadraticFeeRate = 0.07;
    private const double DefaultPolymarketFeeRate = 0.0;
    private const double MaxCoherentOverround = 0.25;

    private readonly IWheelMathEngine _wheelMath;

    /// <summary>
    /// Initializes a new instance of <see cref="MicrostructureAnalyzer"/>.
    /// </summary>
    /// <param name="wheelMath">Stateless native probability and odds engine.</param>
    public MicrostructureAnalyzer(IWheelMathEngine wheelMath)
    {
        ArgumentNullException.ThrowIfNull(wheelMath);
        _wheelMath = wheelMath;
    }

    /// <summary>
    /// Computes <see cref="MicrostructureSummaryDto"/> for a synced event's open child contracts.
    /// For single-market binary events, evaluates the complementary YES/NO two-outcome book;
    /// for multi-outcome events, evaluates the active child YES contracts together.
    /// </summary>
    public MicrostructureSummaryDto Analyze(
        MarketVenue venue,
        bool mutuallyExclusive,
        IReadOnlyList<ChildMarketDto> childMarkets,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(childMarkets);

        List<ChildMarketDto> quotedOpen = childMarkets
            .Where(m => m.Status == MarketStatus.Open && m.YesAskBps > 0 && m.YesAskBps < QuoteMath.MaxBps)
            .ToList();

        if (quotedOpen.Count == 0)
        {
            return new MicrostructureSummaryDto(0.0, 0.0, false, 0, []);
        }

        FeeScheduleKind defaultFeeModel = venue == MarketVenue.Kalshi
            ? FeeScheduleKind.QuadraticVariance
            : FeeScheduleKind.None;

        if (quotedOpen.Count == 1 || !mutuallyExclusive)
        {
            return AnalyzeSingleBinary(quotedOpen[0], venue, defaultFeeModel, asOfUtc);
        }

        int n = quotedOpen.Count;
        double[] bids = new double[n];
        double[] asks = new double[n];
        double[] feeRates = new double[n];
        double spreadSumBps = 0.0;

        for (int i = 0; i < n; i++)
        {
            ChildMarketDto m = quotedOpen[i];
            double rawAsk = ClampOpenProbability(m.YesAskBps / 10_000.0);
            double rawBid = m.YesBidBps > 0 && m.YesBidBps <= m.YesAskBps
                ? ClampOpenProbability(m.YesBidBps / 10_000.0)
                : Math.Max(0.0001, rawAsk - 0.01);

            double feeRate = ResolveFeeRate(venue, m, asOfUtc);
            bids[i] = rawBid;
            asks[i] = rawAsk;
            feeRates[i] = feeRate;

            Result<EffectiveQuote> eff = _wheelMath.ComputeEffectiveBidAsk(rawBid, rawAsk, feeRate, defaultFeeModel);
            spreadSumBps += eff.IsSuccess
                ? Math.Max(0.0, (eff.Value.EffectiveAsk - eff.Value.EffectiveBid) * 10_000.0)
                : Math.Max(0.0, (rawAsk - rawBid) * 10_000.0);
        }

        Result<ImpliedProbabilitiesResult> implied = _wheelMath.ExtractImpliedProbabilities(
            bids,
            asks,
            feeRates,
            defaultFeeModel,
            QuoteBasisKind.Mid,
            OverroundRemovalMethod.Multiplicative);

        if (implied.IsFailure)
        {
            return new MicrostructureSummaryDto(0.0, Math.Round(spreadSumBps / n, 1), false, n, []);
        }

        double overround = implied.Value.Overround;
        bool coherent = !double.IsNaN(overround) && overround >= -0.05 && overround <= MaxCoherentOverround;

        return new MicrostructureSummaryDto(
            Math.Round(overround, 4),
            Math.Round(spreadSumBps / n, 1),
            coherent,
            n,
            implied.Value.ImpliedProbabilities);
    }

    private MicrostructureSummaryDto AnalyzeSingleBinary(
        ChildMarketDto m,
        MarketVenue venue,
        FeeScheduleKind feeModel,
        DateTimeOffset asOfUtc)
    {
        double yesAsk = ClampOpenProbability(m.YesAskBps / 10_000.0);
        double yesBid = m.YesBidBps > 0 && m.YesBidBps <= m.YesAskBps
            ? ClampOpenProbability(m.YesBidBps / 10_000.0)
            : Math.Max(0.0001, yesAsk - 0.01);

        double noAsk = m.NoAskBps > 0 && m.NoAskBps < QuoteMath.MaxBps
            ? ClampOpenProbability(m.NoAskBps / 10_000.0)
            : ClampOpenProbability(1.0 - yesBid);
        double noBid = m.NoBidBps > 0 && m.NoBidBps <= m.NoAskBps
            ? ClampOpenProbability(m.NoBidBps / 10_000.0)
            : ClampOpenProbability(1.0 - yesAsk);

        if (noBid > noAsk)
        {
            noBid = Math.Max(0.0001, noAsk - 0.01);
        }

        double feeRate = ResolveFeeRate(venue, m, asOfUtc);
        double[] bids = [yesBid, noBid];
        double[] asks = [yesAsk, noAsk];
        double[] fees = [feeRate, feeRate];

        Result<EffectiveQuote> yesEff = _wheelMath.ComputeEffectiveBidAsk(yesBid, yesAsk, feeRate, feeModel);
        double spreadBps = yesEff.IsSuccess
            ? Math.Max(0.0, (yesEff.Value.EffectiveAsk - yesEff.Value.EffectiveBid) * 10_000.0)
            : Math.Max(0.0, (yesAsk - yesBid) * 10_000.0);

        Result<ImpliedProbabilitiesResult> implied = _wheelMath.ExtractImpliedProbabilities(
            bids,
            asks,
            fees,
            feeModel,
            QuoteBasisKind.Mid,
            OverroundRemovalMethod.Multiplicative);

        if (implied.IsFailure)
        {
            return new MicrostructureSummaryDto(0.0, Math.Round(spreadBps, 1), false, 1, []);
        }

        double overround = implied.Value.Overround;
        bool coherent = !double.IsNaN(overround) && overround >= -0.05 && overround <= MaxCoherentOverround;

        return new MicrostructureSummaryDto(
            Math.Round(overround, 4),
            Math.Round(spreadBps, 1),
            coherent,
            2,
            implied.Value.ImpliedProbabilities);
    }

    private static double ResolveFeeRate(MarketVenue venue, ChildMarketDto market, DateTimeOffset asOfUtc)
    {
        if (market.FeeWaiverExpirationTime.HasValue && market.FeeWaiverExpirationTime.Value > asOfUtc)
        {
            return 0.0;
        }

        double baseRate = venue == MarketVenue.Kalshi
            ? DefaultKalshiQuadraticFeeRate
            : DefaultPolymarketFeeRate;

        if (market.FeeMultiplierOverride.HasValue && market.FeeMultiplierOverride.Value >= 0m)
        {
            return Math.Clamp(baseRate * (double)market.FeeMultiplierOverride.Value, 0.0, 0.25);
        }

        return baseRate;
    }

    private static double ClampOpenProbability(double p) => Math.Clamp(p, 0.0001, 0.9999);
}
