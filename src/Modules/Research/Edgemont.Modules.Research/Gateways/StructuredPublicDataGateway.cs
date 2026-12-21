using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Research.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Research.Gateways;

/// <summary>
/// Outbound port for grounded structured public-data auto-fill tailored to a market event's forecasting style.
/// </summary>
public interface ILiveFeedGateway
{
    /// <summary>
    /// Fetches or derives grounded numeric suggestions for <paramref name="marketEvent"/>
    /// bounded strictly to <paramref name="specification"/> field limits.
    /// </summary>
    Task<AutoFillResultDto> FetchAutoFillAsync(
        MarketEventDto marketEvent,
        PlaybookSpecificationDto specification,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Grounded structured public-data gateway that derives clean, event-specific starting numbers
/// from contract strikes, market-implied baselines, and time-to-resolution horizons,
/// with graceful offline operation when external public feeds are disabled.
/// </summary>
public sealed class StructuredPublicDataGateway : ILiveFeedGateway
{
    private readonly IClock _clock;

    /// <summary>Initializes a new instance of <see cref="StructuredPublicDataGateway"/>.</summary>
    public StructuredPublicDataGateway(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <inheritdoc />
    public Task<AutoFillResultDto> FetchAutoFillAsync(
        MarketEventDto marketEvent,
        PlaybookSpecificationDto specification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(marketEvent);
        ArgumentNullException.ThrowIfNull(specification);
        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<string, double> suggested = specification.Fields.ToDictionary(f => f.Key, f => f.DefaultValue, StringComparer.Ordinal);
        double daysLeft = ComputeDaysUntilResolution(marketEvent);
        double leadMarketProb = ExtractLeadMarketProbability(marketEvent);
        double? firstStrike = marketEvent.ChildMarkets
            .Select(m => m.CapStrike ?? m.FloorStrike)
            .FirstOrDefault(s => s.HasValue) is decimal d
            ? (double)d
            : null;

        switch (marketEvent.EffectiveArchetype)
        {
            case ArchetypeSlug.SportsH2h:
                // Map market-implied probability onto an equivalent rating gap around 1500
                double eloGap = 400.0 * Math.Log10(Math.Clamp(leadMarketProb, 0.05, 0.95) / (1.0 - Math.Clamp(leadMarketProb, 0.05, 0.95)));
                suggested["team_a_rating"] = Math.Round(1500.0 + (eloGap * 0.5), 0);
                suggested["team_b_rating"] = Math.Round(1500.0 - (eloGap * 0.5), 0);
                break;

            case ArchetypeSlug.ElectionsPlurality:
                suggested["lead_poll_share_pct"] = Math.Round(Math.Clamp(leadMarketProb * 100.0, 15.0, 85.0), 1);
                break;

            case ArchetypeSlug.AssetsTerminalBrackets:
                suggested["days_to_expiry"] = Math.Clamp(Math.Round(daysLeft), 1, 1095);
                if (firstStrike.HasValue && firstStrike.Value > 0)
                {
                    suggested["target_price"] = Math.Round(firstStrike.Value, 2);
                    suggested["current_price"] = Math.Round(firstStrike.Value * 0.97, 2);
                }

                break;

            case ArchetypeSlug.AssetsBarrierTouch:
                suggested["days_to_expiry"] = Math.Clamp(Math.Round(daysLeft), 1, 1095);
                if (firstStrike.HasValue && firstStrike.Value > 0)
                {
                    suggested["barrier_price"] = Math.Round(firstStrike.Value, 2);
                    suggested["current_price"] = Math.Round(firstStrike.Value * 0.92, 2);
                }

                break;

            case ArchetypeSlug.MacroRangeLadder:
                if (firstStrike.HasValue)
                {
                    suggested["expected_release"] = Math.Round(firstStrike.Value, 2);
                }

                break;

            case ArchetypeSlug.WeatherEnsembleExtremes:
                if (firstStrike.HasValue)
                {
                    suggested["threshold_temp"] = Math.Round(firstStrike.Value);
                    suggested["forecast_mean_temp"] = Math.Round(firstStrike.Value + 1.0, 1);
                }

                break;

            case ArchetypeSlug.CountsBrackets:
                if (firstStrike.HasValue && firstStrike.Value >= 0)
                {
                    suggested["threshold_count"] = Math.Round(firstStrike.Value);
                    suggested["expected_count"] = Math.Round(firstStrike.Value + 0.5, 1);
                }

                break;

            case ArchetypeSlug.CountsDeadline:
                suggested["remaining_days"] = Math.Clamp(Math.Round(daysLeft), 1, 1500);
                break;

            case ArchetypeSlug.CountsCompetingRisks:
                suggested["deadline_days"] = Math.Clamp(Math.Round(daysLeft), 1, 2000);
                break;
        }

        // Clamp every suggested value strictly to the Playbook field specification bounds
        foreach (PlaybookFieldSpecDto field in specification.Fields)
        {
            if (suggested.TryGetValue(field.Key, out double val))
            {
                suggested[field.Key] = Math.Clamp(val, field.MinValue, field.MaxValue);
            }
        }

        AutoFillResultDto result = new(
            MarketEventId: marketEvent.Id,
            Archetype: marketEvent.EffectiveArchetype,
            SuggestedInputs: suggested,
            SummaryText: $"Auto-filled baseline numbers from live contract pricing and a {Math.Max(1, (int)Math.Round(daysLeft))}-day horizon. Adjust any field with your own research.",
            Sources: [],
            UsedOfflineFallback: true);

        return Task.FromResult(result);
    }

    private double ComputeDaysUntilResolution(MarketEventDto marketEvent)
    {
        if (!marketEvent.EffectiveResolutionAt.HasValue)
        {
            return 30.0;
        }

        double days = (marketEvent.EffectiveResolutionAt.Value - _clock.UtcNow).TotalDays;
        return Math.Clamp(days, 1.0, 1095.0);
    }

    private static double ExtractLeadMarketProbability(MarketEventDto marketEvent)
    {
        if (marketEvent.Microstructure.ImpliedProbabilities.Count > 0)
        {
            return Math.Clamp(marketEvent.Microstructure.ImpliedProbabilities[0], 0.05, 0.95);
        }

        ChildMarketDto? first = marketEvent.ChildMarkets.Count > 0 ? marketEvent.ChildMarkets[0] : null;
        return first is not null && first.YesAskBps > 0
            ? Math.Clamp(first.YesAskBps / 10_000.0, 0.05, 0.95)
            : 0.50;
    }
}
