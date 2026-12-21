using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Contracts;

/// <summary>
/// Supported external prediction-market venues for scoped event ingestion.
/// </summary>
public enum MarketVenue
{
    /// <summary>Kalshi regulated event contracts exchange.</summary>
    Kalshi = 0,

    /// <summary>Polymarket prediction markets venue.</summary>
    Polymarket = 1,
}

/// <summary>
/// Strict lifecycle status of a synced market event or child contract.
/// Venue states such as <c>"initialized"</c>, <c>"unopened"</c>, <c>"determined"</c>,
/// and <c>"disputed"</c> MUST NEVER default to <see cref="Open"/>.
/// </summary>
public enum MarketStatus
{
    /// <summary>Actively open and tradable on the venue.</summary>
    Open = 0,

    /// <summary>Not open for trading (initialized, unopened, paused, closed, determined, or disputed).</summary>
    Closed = 1,

    /// <summary>Finalized and settled on the venue.</summary>
    Settled = 2,
}

/// <summary>
/// Exhaustive 14-variant forecasting archetype taxonomy matching migration <c>0004_market_events.sql</c>.
/// Each archetype maps deterministically to one <see cref="DomainCategory"/> and one Guided Playbook.
/// </summary>
public enum ArchetypeSlug
{
    /// <summary>Two-sided head-to-head sports matchup (<c>sports_h2h</c>).</summary>
    SportsH2h = 0,

    /// <summary>Three-way sports outcome including draw (<c>sports_three_way</c>).</summary>
    SportsThreeWay = 1,

    /// <summary>Multi-competitor tournament or championship field (<c>sports_field</c>).</summary>
    SportsField = 2,

    /// <summary>Single-district or national plurality election (<c>elections_plurality</c>).</summary>
    ElectionsPlurality = 3,

    /// <summary>Correlated multi-state or Electoral College election (<c>elections_multistate</c>).</summary>
    ElectionsMultistate = 4,

    /// <summary>Multi-candidate ranked or approval political choice (<c>elections_choice</c>).</summary>
    ElectionsChoice = 5,

    /// <summary>Ordered discrete central-bank or macro policy decision (<c>macro_policy_ordered</c>).</summary>
    MacroPolicyOrdered = 6,

    /// <summary>Continuous macroeconomic release range ladder (<c>macro_range_ladder</c>).</summary>
    MacroRangeLadder = 7,

    /// <summary>Terminal asset or crypto price brackets at expiry (<c>assets_terminal_brackets</c>).</summary>
    AssetsTerminalBrackets = 8,

    /// <summary>Path-dependent asset barrier touch before expiry (<c>assets_barrier_touch</c>).</summary>
    AssetsBarrierTouch = 9,

    /// <summary>Weather temperature, precipitation, or storm extreme (<c>weather_ensemble_extremes</c>).</summary>
    WeatherEnsembleExtremes = 10,

    /// <summary>Discrete event count brackets over a window (<c>counts_brackets</c>).</summary>
    CountsBrackets = 11,

    /// <summary>Single milestone completion before a deadline (<c>counts_deadline</c>).</summary>
    CountsDeadline = 12,

    /// <summary>Competing risks: which milestone happens first (<c>counts_competing_risks</c>).</summary>
    CountsCompetingRisks = 13,
}

/// <summary>
/// Canonical database slug conversions, plain-English display labels, and strict venue status mapping
/// for <see cref="MarketVenue"/>, <see cref="MarketStatus"/>, and <see cref="ArchetypeSlug"/>.
/// </summary>
public static class MarketEventEnumExtensions
{
    /// <summary>All 14 canonical forecasting archetypes in display order.</summary>
    public static readonly IReadOnlyList<ArchetypeSlug> AllArchetypes =
    [
        ArchetypeSlug.SportsH2h,
        ArchetypeSlug.SportsThreeWay,
        ArchetypeSlug.SportsField,
        ArchetypeSlug.ElectionsPlurality,
        ArchetypeSlug.ElectionsMultistate,
        ArchetypeSlug.ElectionsChoice,
        ArchetypeSlug.MacroPolicyOrdered,
        ArchetypeSlug.MacroRangeLadder,
        ArchetypeSlug.AssetsTerminalBrackets,
        ArchetypeSlug.AssetsBarrierTouch,
        ArchetypeSlug.WeatherEnsembleExtremes,
        ArchetypeSlug.CountsBrackets,
        ArchetypeSlug.CountsDeadline,
        ArchetypeSlug.CountsCompetingRisks,
    ];

    /// <summary>Returns the canonical lowercase database slug for <paramref name="venue"/>.</summary>
    public static string ToSlug(this MarketVenue venue) => venue switch
    {
        MarketVenue.Kalshi => "kalshi",
        MarketVenue.Polymarket => "polymarket",
        _ => throw new ArgumentOutOfRangeException(nameof(venue), venue, "Unknown market venue."),
    };

    /// <summary>Returns the plain-English display label for <paramref name="venue"/>.</summary>
    public static string ToDisplayLabel(this MarketVenue venue) => venue switch
    {
        MarketVenue.Kalshi => "Kalshi",
        MarketVenue.Polymarket => "Polymarket",
        _ => throw new ArgumentOutOfRangeException(nameof(venue), venue, "Unknown market venue."),
    };

    /// <summary>Parses a canonical venue slug into a <see cref="MarketVenue"/>.</summary>
    public static Result<MarketVenue> ParseVenueSlug(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "kalshi" => Result<MarketVenue>.Success(MarketVenue.Kalshi),
            "polymarket" => Result<MarketVenue>.Success(MarketVenue.Polymarket),
            _ => Result<MarketVenue>.Failure(
                DomainError.Validation("market_events.venue_unknown", "Unrecognized market venue.")),
        };

    /// <summary>Returns the canonical lowercase database slug for <paramref name="status"/>.</summary>
    public static string ToSlug(this MarketStatus status) => status switch
    {
        MarketStatus.Open => "open",
        MarketStatus.Closed => "closed",
        MarketStatus.Settled => "settled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown market status."),
    };

    /// <summary>Returns the plain-English display label for <paramref name="status"/>.</summary>
    public static string ToDisplayLabel(this MarketStatus status) => status switch
    {
        MarketStatus.Open => "Open",
        MarketStatus.Closed => "Closed",
        MarketStatus.Settled => "Settled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown market status."),
    };

    /// <summary>
    /// Strictly maps a raw venue status string to <see cref="MarketStatus"/>.
    /// Only explicit live-trading statuses (<c>"open"</c>, <c>"active"</c>) map to <see cref="MarketStatus.Open"/>.
    /// Pre-open or post-close states (<c>"initialized"</c>, <c>"unopened"</c>, <c>"determined"</c>,
    /// <c>"disputed"</c>, <c>"paused"</c>, <c>"closed"</c>, or unrecognized values) NEVER map to <see cref="MarketStatus.Open"/>.
    /// </summary>
    /// <param name="rawStatus">Raw status value received from a venue API.</param>
    /// <returns>Mapped <see cref="MarketStatus"/>.</returns>
    public static MarketStatus MapVenueStatus(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus))
        {
            return MarketStatus.Closed;
        }

        return rawStatus.Trim().ToLowerInvariant() switch
        {
            "open" or "active" => MarketStatus.Open,
            "settled" or "finalized" or "resolved" => MarketStatus.Settled,
            // Explicitly non-tradable states: initialized, unopened, determined, disputed, closed, inactive, paused, etc.
            _ => MarketStatus.Closed,
        };
    }

    /// <summary>Returns the canonical snake_case database slug for <paramref name="archetype"/>.</summary>
    public static string ToSlug(this ArchetypeSlug archetype) => archetype switch
    {
        ArchetypeSlug.SportsH2h => "sports_h2h",
        ArchetypeSlug.SportsThreeWay => "sports_three_way",
        ArchetypeSlug.SportsField => "sports_field",
        ArchetypeSlug.ElectionsPlurality => "elections_plurality",
        ArchetypeSlug.ElectionsMultistate => "elections_multistate",
        ArchetypeSlug.ElectionsChoice => "elections_choice",
        ArchetypeSlug.MacroPolicyOrdered => "macro_policy_ordered",
        ArchetypeSlug.MacroRangeLadder => "macro_range_ladder",
        ArchetypeSlug.AssetsTerminalBrackets => "assets_terminal_brackets",
        ArchetypeSlug.AssetsBarrierTouch => "assets_barrier_touch",
        ArchetypeSlug.WeatherEnsembleExtremes => "weather_ensemble_extremes",
        ArchetypeSlug.CountsBrackets => "counts_brackets",
        ArchetypeSlug.CountsDeadline => "counts_deadline",
        ArchetypeSlug.CountsCompetingRisks => "counts_competing_risks",
        _ => throw new ArgumentOutOfRangeException(nameof(archetype), archetype, "Unknown archetype."),
    };

    /// <summary>Returns the plain-English forecast style label for <paramref name="archetype"/>.</summary>
    public static string ToDisplayLabel(this ArchetypeSlug archetype) => archetype switch
    {
        ArchetypeSlug.SportsH2h => "Head-to-Head Matchup",
        ArchetypeSlug.SportsThreeWay => "Three-Way Matchup (Win / Draw / Loss)",
        ArchetypeSlug.SportsField => "Tournament or Championship Field",
        ArchetypeSlug.ElectionsPlurality => "Single-Race Election",
        ArchetypeSlug.ElectionsMultistate => "Multi-State Election Map",
        ArchetypeSlug.ElectionsChoice => "Multi-Candidate Political Choice",
        ArchetypeSlug.MacroPolicyOrdered => "Central Bank & Policy Steps",
        ArchetypeSlug.MacroRangeLadder => "Economic Data Range Ladder",
        ArchetypeSlug.AssetsTerminalBrackets => "Asset Price Target at Expiry",
        ArchetypeSlug.AssetsBarrierTouch => "Asset Price Touch Before Expiry",
        ArchetypeSlug.WeatherEnsembleExtremes => "Weather & Temperature Forecast",
        ArchetypeSlug.CountsBrackets => "Event Count Brackets",
        ArchetypeSlug.CountsDeadline => "Milestone Before Deadline",
        ArchetypeSlug.CountsCompetingRisks => "Which Milestone Happens First",
        _ => throw new ArgumentOutOfRangeException(nameof(archetype), archetype, "Unknown archetype."),
    };

    /// <summary>Returns the owning <see cref="DomainCategory"/> for <paramref name="archetype"/>.</summary>
    public static DomainCategory ToDomainCategory(this ArchetypeSlug archetype) => archetype switch
    {
        ArchetypeSlug.SportsH2h or ArchetypeSlug.SportsThreeWay or ArchetypeSlug.SportsField => DomainCategory.Sports,
        ArchetypeSlug.ElectionsPlurality or ArchetypeSlug.ElectionsMultistate or ArchetypeSlug.ElectionsChoice => DomainCategory.Elections,
        ArchetypeSlug.MacroPolicyOrdered or ArchetypeSlug.MacroRangeLadder => DomainCategory.Macroecon,
        ArchetypeSlug.AssetsTerminalBrackets or ArchetypeSlug.AssetsBarrierTouch => DomainCategory.Assets,
        ArchetypeSlug.WeatherEnsembleExtremes => DomainCategory.Weather,
        ArchetypeSlug.CountsBrackets or ArchetypeSlug.CountsDeadline or ArchetypeSlug.CountsCompetingRisks => DomainCategory.Counts,
        _ => throw new ArgumentOutOfRangeException(nameof(archetype), archetype, "Unknown archetype."),
    };

    /// <summary>Parses a canonical snake_case archetype slug into an <see cref="ArchetypeSlug"/>.</summary>
    public static Result<ArchetypeSlug> ParseArchetypeSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return Result<ArchetypeSlug>.Failure(
                DomainError.Validation("market_events.archetype_empty", "Forecast style cannot be empty."));
        }

        return slug.Trim().ToLowerInvariant() switch
        {
            "sports_h2h" => Result<ArchetypeSlug>.Success(ArchetypeSlug.SportsH2h),
            "sports_three_way" => Result<ArchetypeSlug>.Success(ArchetypeSlug.SportsThreeWay),
            "sports_field" => Result<ArchetypeSlug>.Success(ArchetypeSlug.SportsField),
            "elections_plurality" => Result<ArchetypeSlug>.Success(ArchetypeSlug.ElectionsPlurality),
            "elections_multistate" => Result<ArchetypeSlug>.Success(ArchetypeSlug.ElectionsMultistate),
            "elections_choice" => Result<ArchetypeSlug>.Success(ArchetypeSlug.ElectionsChoice),
            "macro_policy_ordered" => Result<ArchetypeSlug>.Success(ArchetypeSlug.MacroPolicyOrdered),
            "macro_range_ladder" => Result<ArchetypeSlug>.Success(ArchetypeSlug.MacroRangeLadder),
            "assets_terminal_brackets" => Result<ArchetypeSlug>.Success(ArchetypeSlug.AssetsTerminalBrackets),
            "assets_barrier_touch" => Result<ArchetypeSlug>.Success(ArchetypeSlug.AssetsBarrierTouch),
            "weather_ensemble_extremes" => Result<ArchetypeSlug>.Success(ArchetypeSlug.WeatherEnsembleExtremes),
            "counts_brackets" => Result<ArchetypeSlug>.Success(ArchetypeSlug.CountsBrackets),
            "counts_deadline" => Result<ArchetypeSlug>.Success(ArchetypeSlug.CountsDeadline),
            "counts_competing_risks" => Result<ArchetypeSlug>.Success(ArchetypeSlug.CountsCompetingRisks),
            _ => Result<ArchetypeSlug>.Failure(
                DomainError.Validation("market_events.archetype_unknown", "Unrecognized forecast style.")),
        };
    }
}
