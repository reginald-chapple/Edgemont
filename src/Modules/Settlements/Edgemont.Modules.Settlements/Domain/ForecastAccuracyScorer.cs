using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Settlements.Domain;

/// <summary>
/// Scores settled Playbook forecasts on a plain-English <c>0..100</c> accuracy scale powered by
/// <see cref="IWheelMathEngine.ComputeBinaryBrierScore"/> and compares forecast calibration
/// against entry market implied probabilities.
/// </summary>
public sealed class ForecastAccuracyScorer
{
    private readonly IWheelMathEngine _wheelMath;

    /// <summary>Initializes a new instance of <see cref="ForecastAccuracyScorer"/>.</summary>
    public ForecastAccuracyScorer(IWheelMathEngine wheelMath)
    {
        ArgumentNullException.ThrowIfNull(wheelMath);
        _wheelMath = wheelMath;
    }

    /// <summary>
    /// Computes the calibrated accuracy score (<c>0..100</c>), market comparison, and plain-English verdict
    /// (<c>Spot on</c>, <c>Beat the market</c>, <c>Close call</c>, or <c>Missed</c>) for a settled forecast.
    /// </summary>
    public ForecastAccuracyScoreDto ScoreForecast(
        PlaybookForecastDto forecast,
        string settledTicker,
        PositionSide resolvedOutcome,
        DateTimeOffset scoredAt)
    {
        ArgumentNullException.ThrowIfNull(forecast);

        PlaybookOptionAnalysisDto? matchedOption = forecast.Options.FirstOrDefault(
            o => string.Equals(o.MarketTicker, settledTicker, StringComparison.OrdinalIgnoreCase))
            ?? (forecast.Options.Count > 0 ? forecast.Options[0] : null);

        bool yesOccurred = resolvedOutcome == PositionSide.Yes;
        double modelYesProb = matchedOption is not null
            ? Math.Clamp(matchedOption.ForecastProbability, 0.001, 0.999)
            : 0.5;
        double? marketYesProb = matchedOption is not null
            ? Math.Clamp(matchedOption.MarketImpliedProbability, 0.001, 0.999)
            : null;

        Result<double> modelBrierRes = _wheelMath.ComputeBinaryBrierScore(modelYesProb, yesOccurred);
        double modelBrier = modelBrierRes.IsSuccess
            ? modelBrierRes.Value
            : Math.Pow(modelYesProb - (yesOccurred ? 1.0 : 0.0), 2);
        double accuracyScore = Math.Clamp(Math.Round((1.0 - modelBrier) * 100.0, 1), 0.0, 100.0);

        double? marketAccuracyScore = null;
        if (marketYesProb.HasValue)
        {
            Result<double> marketBrierRes = _wheelMath.ComputeBinaryBrierScore(marketYesProb.Value, yesOccurred);
            double marketBrier = marketBrierRes.IsSuccess
                ? marketBrierRes.Value
                : Math.Pow(marketYesProb.Value - (yesOccurred ? 1.0 : 0.0), 2);
            marketAccuracyScore = Math.Clamp(Math.Round((1.0 - marketBrier) * 100.0, 1), 0.0, 100.0);
        }

        bool calledCorrectly = (yesOccurred && modelYesProb >= 0.5) || (!yesOccurred && modelYesProb < 0.5);
        bool? beatMarket = marketAccuracyScore.HasValue ? accuracyScore > marketAccuracyScore.Value : null;

        string verdict = accuracyScore >= 85.0
            ? "Spot on"
            : beatMarket == true && accuracyScore >= 60.0
                ? "Beat the market"
                : accuracyScore >= 50.0
                    ? "Close call"
                    : "Missed";

        string outcomeText = yesOccurred ? "YES" : "NO";
        string summary = marketAccuracyScore.HasValue
            ? $"Resolved {outcomeText}. Your forecast scored {accuracyScore:0.1}/100 vs. market {marketAccuracyScore.Value:0.1}/100 ({verdict})."
            : $"Resolved {outcomeText}. Your forecast scored {accuracyScore:0.1}/100 ({verdict}).";

        return new ForecastAccuracyScoreDto(
            ScoreId: Guid.CreateVersion7(),
            StrategyId: forecast.StrategyId,
            ForecastId: forecast.ForecastId,
            MarketEventId: forecast.MarketEventId,
            AccuracyScore: accuracyScore,
            MarketAccuracyScore: marketAccuracyScore,
            SettledOptionCount: 1,
            CorrectCalls: calledCorrectly ? 1 : 0,
            BeatMarket: beatMarket,
            VerdictLabel: verdict,
            SettledSummary: summary,
            ScoredAt: scoredAt);
    }
}
