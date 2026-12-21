using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Playbooks.Contracts;

namespace Edgemont.Modules.Playbooks.Domain;

/// <summary>
/// Authoritative catalog of all 14 plain-English Guided Event Playbook specifications.
/// Every label and guidance prompt is written in clear everyday language with zero
/// statistical or solver jargon.
/// </summary>
public static class PlaybookCatalog
{
    private static readonly Dictionary<ArchetypeSlug, PlaybookSpecificationDto> Specs =
        BuildSpecifications().ToDictionary(s => s.Archetype);

    /// <summary>Returns the Guided Playbook specification for <paramref name="archetype"/>.</summary>
    public static PlaybookSpecificationDto Get(ArchetypeSlug archetype) =>
        Specs.TryGetValue(archetype, out PlaybookSpecificationDto? spec)
            ? spec
            : throw new ArgumentOutOfRangeException(nameof(archetype), archetype, "Unknown forecasting archetype.");

    /// <summary>Returns all 14 Guided Playbook specifications in canonical order.</summary>
    public static IReadOnlyList<PlaybookSpecificationDto> ListAll() =>
        MarketEventEnumExtensions.AllArchetypes.Select(Get).ToArray();

    /// <summary>Merges user-supplied inputs over the Playbook's default field values, clamping to valid bounds.</summary>
    public static IReadOnlyDictionary<string, double> NormalizeInputs(
        ArchetypeSlug archetype,
        IReadOnlyDictionary<string, double>? supplied)
    {
        PlaybookSpecificationDto spec = Get(archetype);
        Dictionary<string, double> normalized = new(StringComparer.Ordinal);
        foreach (PlaybookFieldSpecDto field in spec.Fields)
        {
            double raw = field.DefaultValue;
            if (supplied is not null &&
                supplied.TryGetValue(field.Key, out double candidate) &&
                double.IsFinite(candidate))
            {
                raw = candidate;
            }

            normalized[field.Key] = Math.Clamp(raw, field.MinValue, field.MaxValue);
        }

        return normalized;
    }

    private static IReadOnlyList<PlaybookSpecificationDto> BuildSpecifications() =>
    [
        new(
            ArchetypeSlug.SportsH2h,
            "Head-to-Head Matchup Playbook",
            "Compares both sides' overall strength ratings and home-field edge to estimate each side's true win chance.",
            "Check recent team strength ratings, injuries, and venue advantage before entering your numbers.",
            [
                new("team_a_rating", "Side A Strength Rating", "Overall rating for the primary listed side (1500 is league average).", PlaybookFieldKind.Number, 1580, 900, 2200, 5),
                new("team_b_rating", "Side B Strength Rating", "Overall rating for the opponent (1500 is league average).", PlaybookFieldKind.Number, 1500, 900, 2200, 5),
                new("home_advantage", "Home Venue Edge (Points)", "Positive if Side A is at home, negative if away, 0 for neutral site.", PlaybookFieldKind.Number, 35, -150, 150, 5),
                new("confidence_level", "Estimate Confidence (%)", "How sure you are in these ratings (higher means less safety haircut).", PlaybookFieldKind.Percentage, 70, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.SportsThreeWay,
            "Three-Way Matchup Playbook (Win / Draw / Loss)",
            "Uses each side's expected scoring rate to estimate clean Win, Draw, and Loss probabilities that sum to 100%.",
            "Look up expected goals or scoring rates for both sides and whether low-scoring draws are common.",
            [
                new("home_expected_goals", "Home Expected Goals", "Average goals expected from the home side.", PlaybookFieldKind.Number, 1.55, 0.2, 5.0, 0.05),
                new("away_expected_goals", "Away Expected Goals", "Average goals expected from the away side.", PlaybookFieldKind.Number, 1.15, 0.2, 5.0, 0.05),
                new("draw_tightness", "Low-Score Draw Adjustment", "Slight adjustment for tight defensive matches (-0.15 to +0.15; 0 for standard).", PlaybookFieldKind.Number, -0.04, -0.15, 0.15, 0.01),
                new("confidence_level", "Estimate Confidence (%)", "How reliable your scoring inputs are.", PlaybookFieldKind.Percentage, 68, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.SportsField,
            "Tournament or Championship Field Playbook",
            "Ranks the leading contender against the rest of the field using relative strength scores so all contenders sum to 100%.",
            "Rate the favorite and how steep the drop-off is to the rest of the tournament field.",
            [
                new("top_contender_edge", "Top Contender Strength Edge", "How much stronger the leading option is than the next contender (0 = even).", PlaybookFieldKind.Number, 0.55, -2.0, 3.0, 0.05),
                new("field_spread", "Field Separation", "How wide the talent gap is across the remaining contenders.", PlaybookFieldKind.Number, 0.35, 0.05, 2.0, 0.05),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your relative contender rankings.", PlaybookFieldKind.Percentage, 65, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.ElectionsPlurality,
            "Single-Race Election Playbook",
            "Adjusts recent poll shares for real-world survey error and undecided voters to estimate each candidate's win chance.",
            "Enter the leading candidate's poll share, total survey sample size, and expected polling error.",
            [
                new("lead_poll_share_pct", "Leading Candidate Poll Share (%)", "Current weighted poll share for the primary listed candidate.", PlaybookFieldKind.Percentage, 52.5, 5, 95, 0.5),
                new("sample_size", "Combined Survey Sample Size", "Total likely-voter respondents across recent quality polls.", PlaybookFieldKind.WholeNumber, 1200, 100, 50000, 100),
                new("polling_error_mult", "Polling Error Cushion", "1.0 = textbook survey only; 1.5–2.5 = realistic late-swing cushion.", PlaybookFieldKind.Number, 1.5, 1.0, 4.0, 0.1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in the polling average.", PlaybookFieldKind.Percentage, 65, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.ElectionsMultistate,
            "Multi-State Election Map Playbook",
            "Simulates correlated swing states moving together to estimate the probability of winning the overall majority.",
            "Enter the average swing-state lean, typical state polling uncertainty, and how strongly states move together.",
            [
                new("swing_lean_pct", "Average Swing-State Lead (%)", "Positive favors the primary listed side; negative favors the opponent.", PlaybookFieldKind.Number, 1.8, -15.0, 15.0, 0.2),
                new("state_uncertainty_pct", "State Polling Error (%)", "Typical margin-of-error swing in key battleground states.", PlaybookFieldKind.Number, 3.2, 0.8, 10.0, 0.2),
                new("national_wave_corr", "Shared National Wave (0–0.9)", "How tightly battleground states swing together on election night.", PlaybookFieldKind.Number, 0.55, 0.0, 0.9, 0.05),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your battleground map assumptions.", PlaybookFieldKind.Percentage, 62, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.ElectionsChoice,
            "Multi-Candidate Political Choice Playbook",
            "Combines voter group preferences across multiple candidates to estimate expected support and win chances.",
            "Enter the primary candidate's net appeal advantage and how sharply voters split across the field.",
            [
                new("primary_appeal", "Primary Candidate Appeal Edge", "Relative voter appeal advantage for the primary listed option.", PlaybookFieldKind.Number, 0.45, -2.5, 2.5, 0.05),
                new("challenger_appeal", "Main Challenger Appeal", "Relative voter appeal of the strongest rival.", PlaybookFieldKind.Number, 0.15, -2.5, 2.5, 0.05),
                new("voter_clarity", "Voter Clarity", "Higher values mean voters rally cleanly behind the front-runner.", PlaybookFieldKind.Number, 1.0, 0.3, 3.0, 0.1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your voter-preference read.", PlaybookFieldKind.Percentage, 62, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.MacroPolicyOrdered,
            "Central Bank & Policy Steps Playbook",
            "Separates the chance of a policy hold from the size and direction of a rate move across ordered steps.",
            "Estimate how likely policymakers are to change rates at this meeting and which direction economic data leans.",
            [
                new("move_chance_pct", "Chance of Any Rate Move (%)", "Probability policymakers change rates rather than holding steady.", PlaybookFieldKind.Percentage, 65, 5, 98, 1),
                new("policy_lean", "Direction Lean (-2 Cut to +2 Hike)", "Negative leans toward rate cuts; positive leans toward hikes.", PlaybookFieldKind.Number, -0.45, -2.5, 2.5, 0.05),
                new("meeting_uncertainty", "Meeting Uncertainty", "1.0 = normal guidance; higher = divided committee.", PlaybookFieldKind.Number, 1.0, 0.4, 2.5, 0.1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your policy outlook.", PlaybookFieldKind.Percentage, 70, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.MacroRangeLadder,
            "Economic Data Range Ladder Playbook",
            "Turns your consensus point forecast and surprise range into clean probabilities across every release bracket.",
            "Enter your expected headline release number, typical surprise spread, and whether upside or downside surprises are more likely.",
            [
                new("expected_release", "Expected Release Number", "Your central forecast for the upcoming economic print (e.g., 2.8 for 2.8%).", PlaybookFieldKind.Number, 2.8, -10.0, 500.0, 0.1),
                new("surprise_spread", "Typical Forecast Spread", "One-step typical miss size around consensus (e.g., 0.25).", PlaybookFieldKind.Number, 0.25, 0.05, 100.0, 0.05),
                new("upside_skew", "Upside vs. Downside Tilt", "0 = symmetric; positive = higher upside surprise risk; negative = downside risk.", PlaybookFieldKind.Number, 0.3, -4.0, 4.0, 0.1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your consensus range.", PlaybookFieldKind.Percentage, 68, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.AssetsTerminalBrackets,
            "Asset Price Target at Expiry Playbook",
            "Projects where the asset price could finish at expiry using current price, trend, typical volatility, and days left.",
            "Enter the current live asset price, target threshold, annual volatility, and days until contract expiry.",
            [
                new("current_price", "Current Asset Price", "Latest spot price of the underlying asset.", PlaybookFieldKind.Number, 100.0, 0.01, 10_000_000.0, 1.0),
                new("target_price", "Reference Target Price", "Key threshold price for the contract (auto-used if contract has no strike).", PlaybookFieldKind.Number, 104.0, 0.01, 10_000_000.0, 1.0),
                new("annual_trend_pct", "Expected Annual Trend (%)", "Your physical-world expected annual return (e.g., 8%).", PlaybookFieldKind.Number, 8.0, -80.0, 150.0, 1.0),
                new("annual_volatility_pct", "Annual Price Volatility (%)", "Typical annual price swing (e.g., 20% for stocks, 55% for crypto).", PlaybookFieldKind.Percentage, 35.0, 3.0, 200.0, 1.0),
                new("days_to_expiry", "Days Until Expiry", "Calendar days remaining until the contract closes.", PlaybookFieldKind.WholeNumber, 30, 1, 1095, 1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your volatility and trend inputs.", PlaybookFieldKind.Percentage, 65, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.AssetsBarrierTouch,
            "Asset Price Touch Before Expiry Playbook",
            "Estimates the chance an asset touches a price milestone at any point before the deadline.",
            "Enter the current price, milestone barrier price, annual volatility, and days remaining.",
            [
                new("current_price", "Current Asset Price", "Latest spot price of the underlying asset.", PlaybookFieldKind.Number, 100.0, 0.01, 10_000_000.0, 1.0),
                new("barrier_price", "Milestone Barrier Price", "Price level the asset must touch before expiry.", PlaybookFieldKind.Number, 112.0, 0.01, 10_000_000.0, 1.0),
                new("annual_trend_pct", "Expected Annual Trend (%)", "Expected annual return over the window.", PlaybookFieldKind.Number, 6.0, -80.0, 150.0, 1.0),
                new("annual_volatility_pct", "Annual Price Volatility (%)", "Typical annual price swing.", PlaybookFieldKind.Percentage, 45.0, 3.0, 200.0, 1.0),
                new("days_to_expiry", "Days Until Deadline", "Calendar days remaining before expiry.", PlaybookFieldKind.WholeNumber, 30, 1, 1095, 1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your volatility estimate.", PlaybookFieldKind.Percentage, 65, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.WeatherEnsembleExtremes,
            "Weather & Temperature Forecast Playbook",
            "Blends multiple weather model forecasts and forecast uncertainty to price integer temperature brackets cleanly.",
            "Enter the average forecast reading, low-to-high model spread, and the key contract temperature threshold.",
            [
                new("forecast_mean_temp", "Average Forecast Temperature", "Consensus high/low temperature across major weather models.", PlaybookFieldKind.Number, 74.0, -60.0, 140.0, 0.5),
                new("model_spread_temp", "Weather Model Spread (Degrees)", "Typical disagreement between weather models (e.g., 2.5 degrees).", PlaybookFieldKind.Number, 2.5, 0.5, 25.0, 0.5),
                new("threshold_temp", "Key Temperature Threshold", "Primary integer temperature cutoff for the contract.", PlaybookFieldKind.WholeNumber, 73, -60, 140, 1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in the latest weather forecast run.", PlaybookFieldKind.Percentage, 72, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.CountsBrackets,
            "Event Count Brackets Playbook",
            "Estimates the probability of discrete count brackets (such as storms, launches, or bills) over a time window.",
            "Enter your expected total count, how clustered or variable counts tend to be, and the key threshold.",
            [
                new("expected_count", "Expected Total Count", "Average number of occurrences expected over the window.", PlaybookFieldKind.Number, 4.5, 0.2, 200.0, 0.2),
                new("variability_factor", "Count Variability", "Higher values mean smoother counts; lower values allow bursts.", PlaybookFieldKind.Number, 4.0, 0.5, 50.0, 0.5),
                new("threshold_count", "Key Count Threshold", "Reference integer threshold when contracts do not specify strikes.", PlaybookFieldKind.WholeNumber, 4, 0, 200, 1),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your expected event rate.", PlaybookFieldKind.Percentage, 66, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.CountsDeadline,
            "Milestone Before Deadline Playbook",
            "Estimates the chance a single real-world milestone finishes before the contract deadline given time already elapsed.",
            "Enter the typical total time this milestone takes, how many days have already passed, and days until the deadline.",
            [
                new("typical_total_days", "Typical Completion Time (Days)", "Average total days from start to finish for a milestone like this.", PlaybookFieldKind.Number, 45.0, 1.0, 2000.0, 1.0),
                new("elapsed_days", "Days Already Elapsed", "How many days have already passed without completion.", PlaybookFieldKind.Number, 10.0, 0.0, 1500.0, 1.0),
                new("remaining_days", "Days Remaining to Deadline", "Calendar days left before the contract expires.", PlaybookFieldKind.Number, 30.0, 1.0, 1500.0, 1.0),
                new("momentum_shape", "Completion Momentum", "1.0 = steady daily odds; >1.0 = speeds up as work nears finish; <1.0 = stalls.", PlaybookFieldKind.Number, 1.25, 0.4, 3.5, 0.05),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your timeline estimate.", PlaybookFieldKind.Percentage, 65, 25, 95, 5),
            ]),

        new(
            ArchetypeSlug.CountsCompetingRisks,
            "Which Milestone Happens First Playbook",
            "Compares competing timelines racing against a shared deadline, including the chance that none finish in time.",
            "Enter the typical completion days for the leading milestone, the rival milestone, and the shared contract deadline.",
            [
                new("lead_milestone_days", "Leading Milestone Typical Days", "Expected days until the primary listed milestone finishes.", PlaybookFieldKind.Number, 28.0, 1.0, 2000.0, 1.0),
                new("rival_milestone_days", "Rival Milestone Typical Days", "Expected days until the competing milestone finishes.", PlaybookFieldKind.Number, 42.0, 1.0, 2000.0, 1.0),
                new("deadline_days", "Contract Deadline (Days)", "Days remaining until the contract expires.", PlaybookFieldKind.Number, 30.0, 1.0, 2000.0, 1.0),
                new("confidence_level", "Estimate Confidence (%)", "Confidence in your competing timeline estimates.", PlaybookFieldKind.Percentage, 65, 25, 95, 5),
            ]),
    ];
}
