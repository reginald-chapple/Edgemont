using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Domain;

/// <summary>
/// Input metadata describing a raw prediction-market event prior to archetype classification.
/// </summary>
public sealed record ClassificationInput(
    string VenueCategory,
    string SeriesTicker,
    string EventTicker,
    string Title,
    string SubTitle,
    bool MutuallyExclusive,
    IReadOnlyList<ChildMarketDto> ChildMarkets);

/// <summary>
/// Deterministic classification output assigning a <see cref="DomainCategory"/>, primary <see cref="ArchetypeSlug"/>,
/// confidence score (<c>0..100</c>), plain-English rationale, and runner-up alternatives.
/// </summary>
public sealed record ClassificationResult(
    DomainCategory Domain,
    ArchetypeSlug Archetype,
    int Confidence,
    string Reason,
    IReadOnlyList<AlternativeArchetypeMatchDto> Alternatives);

/// <summary>
/// Pure, deterministic 14-archetype classifier mapping venue metadata, text cues, and child-market structure
/// to Edgemont's exhaustive six-domain / 14-archetype taxonomy.
/// </summary>
/// <remarks>
/// Pipeline:
/// <code>
///   Raw event (category + title + subtitle + tickers + child markets)
///     --&gt; 1. Score all 6 DomainCategory buckets (keyword + venue category + series cues)
///     --&gt; 2. Select winning DomainCategory
///     --&gt; 3. Score domain-specific ArchetypeSlug variants using contract structure &amp; text cues
///     --&gt; 4. Emit primary match + bounded confidence (0..100) + plain-English reason + up to 2 alternatives
/// </code>
/// Thread-safe and stateless.
/// </remarks>
public static class ArchetypeClassifier
{
    private static readonly string[] SportsKeywords =
    [
        "nfl", "nba", "mlb", "nhl", "mls", "ufc", "pga", "atp", "wta", "fifa", "uefa",
        "premier league", "champions league", "la liga", "serie a", "bundesliga",
        "world cup", "super bowl", "stanley cup", "world series", "march madness",
        "tournament", "championship", "playoffs", "match", "game", " fc ", " vs ", " vs. ", " at ",
        "soccer", "football", "basketball", "baseball", "hockey", "tennis", "golf", "boxing", "f1", "formula 1",
    ];

    private static readonly string[] ElectionsKeywords =
    [
        "election", "presidential", "senate", "house", "governor", "mayor", "parliament",
        "primary", "caucus", "nominee", "nomination", "electoral college", "electoral votes",
        "swing state", "battleground", "ballot", "referendum", "vote share", "popular vote",
        "democrat", "republican", "gop", "labour", "conservative party", "prime minister", "president",
    ];

    private static readonly string[] MacroKeywords =
    [
        "fomc", "federal reserve", "fed rate", "fed funds", "interest rate", "rate cut", "rate hike",
        "ecb", "bank of england", "boj", "central bank", "cpi", "inflation", "pce", "gdp",
        "nonfarm", "payrolls", "unemployment", "jobs report", "recession", "treasury yield", "tariff",
    ];

    private static readonly string[] AssetsKeywords =
    [
        "bitcoin", "btc", "ethereum", "eth", "solana", "sol", "crypto", "s&p 500", "spx",
        "nasdaq", "ndx", "dow jones", "gold price", "oil price", "wti", "brent", "eur/usd",
        "stock", "share price", "market cap", "nvda", "aapl", "tsla", "msft", "price of",
    ];

    private static readonly string[] WeatherKeywords =
    [
        "temperature", "high temp", "low temp", "degrees", "fahrenheit", "celsius", "rainfall",
        "precipitation", "snowfall", "hurricane", "tropical storm", "cyclone", "tornado",
        "heatwave", "heat wave", "weather", "climate", "noaa", "nws", "wind speed", "drought",
    ];

    private static readonly string[] CountsKeywords =
    [
        "how many", "number of", "count of", "total ", "at least", "before ", "by ", "deadline",
        "release", "launch", "approve", "approval", "first to", "which happens first", "before the end of",
        "tweets", "posts", "flights", "launches", "ipos", "box office", "milestone", "shutdown",
    ];

    /// <summary>
    /// Classifies <paramref name="input"/> into one of the 14 canonical <see cref="ArchetypeSlug"/> variants.
    /// </summary>
    public static ClassificationResult Classify(ClassificationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        string corpus = BuildNormalizedCorpus(input);
        string categoryText = (input.VenueCategory ?? string.Empty).Trim().ToLowerInvariant();
        int childCount = input.ChildMarkets.Count;

        DomainCategory domain = ClassifyDomain(corpus, categoryText);
        return domain switch
        {
            DomainCategory.Sports => ClassifySports(corpus, input, childCount),
            DomainCategory.Elections => ClassifyElections(corpus, input, childCount),
            DomainCategory.Macroecon => ClassifyMacro(corpus, input, childCount),
            DomainCategory.Assets => ClassifyAssets(corpus, input, childCount),
            DomainCategory.Weather => ClassifyWeather(corpus, childCount),
            DomainCategory.Counts => ClassifyCounts(corpus, input, childCount),
            _ => new ClassificationResult(
                DomainCategory.Counts,
                ArchetypeSlug.CountsDeadline,
                55,
                "Defaulted to milestone-before-deadline forecast style.",
                []),
        };
    }

    private static string BuildNormalizedCorpus(ClassificationInput input)
    {
        string childTitles = input.ChildMarkets.Count == 0
            ? string.Empty
            : string.Join(' ', input.ChildMarkets.Take(8).Select(m => $"{m.Title} {m.YesSubTitle}"));

        return $" {input.VenueCategory} {input.SeriesTicker} {input.EventTicker} {input.Title} {input.SubTitle} {childTitles} "
            .ToLowerInvariant();
    }

    private static DomainCategory ClassifyDomain(string corpus, string categoryText)
    {
        int sports = ScoreCategoryHint(categoryText, "sport", "soccer", "football", "basketball", "baseball", "tennis", "golf")
                     + CountHits(corpus, SportsKeywords) * 20;
        int elections = ScoreCategoryHint(categoryText, "politic", "election", "government")
                        + CountHits(corpus, ElectionsKeywords) * 20;
        int macro = ScoreCategoryHint(categoryText, "econom", "macro", "fed", "finance")
                    + CountHits(corpus, MacroKeywords) * 22;
        int assets = ScoreCategoryHint(categoryText, "crypto", "financial", "market", "stock", "commodit")
                     + CountHits(corpus, AssetsKeywords) * 22;
        int weather = ScoreCategoryHint(categoryText, "weather", "climate", "science")
                      + CountHits(corpus, WeatherKeywords) * 25;
        int counts = ScoreCategoryHint(categoryText, "tech", "culture", "entertainment", "world", "mention", "count")
                     + CountHits(corpus, CountsKeywords) * 16;

        // Disambiguate "finance" category between macro and assets when specific cues appear
        if (ContainsAny(corpus, "fomc", "fed rate", "federal reserve", "cpi", "inflation", "gdp", "payrolls", "unemployment"))
        {
            macro += 30;
        }

        if (ContainsAny(corpus, "bitcoin", "btc", "ethereum", "eth", "s&p 500", "spx", "nasdaq", "gold price", "oil price"))
        {
            assets += 30;
        }

        if (ContainsAny(corpus, "temperature", "hurricane", "rainfall", "snowfall", "high temp", "degrees"))
        {
            weather += 35;
        }

        (DomainCategory Domain, int Score)[] ranked =
        [
            (DomainCategory.Weather, weather),
            (DomainCategory.Sports, sports),
            (DomainCategory.Elections, elections),
            (DomainCategory.Macroecon, macro),
            (DomainCategory.Assets, assets),
            (DomainCategory.Counts, counts),
        ];

        (DomainCategory bestDomain, int bestScore) = ranked.OrderByDescending(x => x.Score).First();
        return bestScore > 0 ? bestDomain : DomainCategory.Counts;
    }

    private static ClassificationResult ClassifySports(string corpus, ClassificationInput input, int childCount)
    {
        bool hasDrawCue = ContainsAny(
            corpus,
            "draw", "tie", "3-way", "three-way", "90 minutes", "regulation",
            "premier league", "champions league", "la liga", "serie a", "bundesliga", "mls", "soccer", "fifa");
        bool hasFieldCue = ContainsAny(
            corpus,
            "winner", "championship", "tournament", "super bowl", "world series", "stanley cup",
            "world cup", "nba finals", "mvp", "masters", "open", "grand slam", "march madness", "gold medal")
            && !ContainsAny(corpus, " vs ", " vs. ", " at ");

        if (hasFieldCue || (input.MutuallyExclusive && childCount >= 4))
        {
            return new ClassificationResult(
                DomainCategory.Sports,
                ArchetypeSlug.SportsField,
                Math.Clamp(76 + Math.Min(childCount, 12), 70, 95),
                "Multi-competitor tournament or championship field with several contenders.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.SportsH2h, 45, "Use head-to-head if narrowed to a single matchup.")]);
        }

        if (hasDrawCue || (input.MutuallyExclusive && childCount == 3))
        {
            return new ClassificationResult(
                DomainCategory.Sports,
                ArchetypeSlug.SportsThreeWay,
                88,
                "Three-outcome sports match supporting home win, draw, or away win.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.SportsH2h, 60, "Use head-to-head if draw is voided or settled in overtime.")]);
        }

        return new ClassificationResult(
            DomainCategory.Sports,
            ArchetypeSlug.SportsH2h,
            86,
            "Two-sided head-to-head sports matchup.",
            [new AlternativeArchetypeMatchDto(ArchetypeSlug.SportsThreeWay, 48, "Switch to three-way if regulation draw is an explicit outcome.")]);
    }

    private static ClassificationResult ClassifyElections(string corpus, ClassificationInput input, int childCount)
    {
        bool isMultistate = ContainsAny(
            corpus,
            "electoral college", "electoral votes", "swing state", "battleground", "presidential map",
            "senate control", "house control", "balance of power", "states won", "multi-state");

        bool isChoice = ContainsAny(
            corpus,
            "primary", "nominee", "nomination", "ranked", "approval", "next prime minister",
            "next leader", "party leader", "cabinet", "running mate", "speaker")
            || (input.MutuallyExclusive && childCount >= 3 && !isMultistate);

        if (isMultistate)
        {
            return new ClassificationResult(
                DomainCategory.Elections,
                ArchetypeSlug.ElectionsMultistate,
                90,
                "Correlated multi-state or chamber-control election event.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.ElectionsPlurality, 58, "Use single-race election if modeling one jurisdiction independently.")]);
        }

        if (isChoice)
        {
            return new ClassificationResult(
                DomainCategory.Elections,
                ArchetypeSlug.ElectionsChoice,
                84,
                "Multi-candidate political selection or nomination race.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.ElectionsPlurality, 62, "Use single-race election for a head-to-head general election.")]);
        }

        return new ClassificationResult(
            DomainCategory.Elections,
            ArchetypeSlug.ElectionsPlurality,
            85,
            "Single-race plurality election outcome.",
            [new AlternativeArchetypeMatchDto(ArchetypeSlug.ElectionsChoice, 52, "Switch to multi-candidate choice if three or more viable contenders compete.")]);
    }

    private static ClassificationResult ClassifyMacro(string corpus, ClassificationInput input, int childCount)
    {
        bool isPolicyOrdered = ContainsAny(
            corpus,
            "fomc", "federal reserve", "fed rate", "fed funds", "rate cut", "rate hike",
            "bps", "basis points", "ecb", "bank of england", "boj", "policy rate", "interest rate decision");

        if (isPolicyOrdered)
        {
            return new ClassificationResult(
                DomainCategory.Macroecon,
                ArchetypeSlug.MacroPolicyOrdered,
                91,
                "Ordered discrete central-bank policy step decision.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.MacroRangeLadder, 55, "Use economic range ladder if modeling a continuous indicator.")]);
        }

        int confidence = (childCount >= 2 || input.ChildMarkets.Any(m => m.FloorStrike.HasValue || m.CapStrike.HasValue)) ? 88 : 80;
        return new ClassificationResult(
            DomainCategory.Macroecon,
            ArchetypeSlug.MacroRangeLadder,
            confidence,
            "Continuous macroeconomic release evaluated across numeric range thresholds.",
            [new AlternativeArchetypeMatchDto(ArchetypeSlug.MacroPolicyOrdered, 45, "Switch to policy steps for discrete central-bank rate moves.")]);
    }

    private static ClassificationResult ClassifyAssets(string corpus, ClassificationInput input, int childCount)
    {
        bool isBarrierTouch = ContainsAny(
            corpus,
            "touch", "hit ", "reach ", "before ", "at any time", "anytime", "intraday", "ever ",
            "all-time high", "ath", "drop below", "fall below", "dip below", "break above");

        if (isBarrierTouch)
        {
            return new ClassificationResult(
                DomainCategory.Assets,
                ArchetypeSlug.AssetsBarrierTouch,
                89,
                "Path-dependent asset barrier touch evaluated at any point before expiry.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.AssetsTerminalBrackets, 56, "Use terminal price brackets if only the closing price at expiry matters.")]);
        }

        int confidence = childCount >= 2 || input.ChildMarkets.Any(m => m.FloorStrike.HasValue || m.CapStrike.HasValue) ? 87 : 82;
        return new ClassificationResult(
            DomainCategory.Assets,
            ArchetypeSlug.AssetsTerminalBrackets,
            confidence,
            "Terminal asset or crypto price evaluated at expiration.",
            [new AlternativeArchetypeMatchDto(ArchetypeSlug.AssetsBarrierTouch, 52, "Switch to barrier touch if hitting the target before expiry settles YES.")]);
    }

    private static ClassificationResult ClassifyWeather(string corpus, int childCount)
    {
        int confidence = ContainsAny(corpus, "temperature", "high temp", "low temp", "hurricane", "rainfall", "snowfall")
            ? 92
            : 80 + Math.Min(childCount, 8);

        return new ClassificationResult(
            DomainCategory.Weather,
            ArchetypeSlug.WeatherEnsembleExtremes,
            Math.Clamp(confidence, 75, 96),
            "Weather or climate threshold forecast suited to ensemble distribution modeling.",
            []);
    }

    private static ClassificationResult ClassifyCounts(string corpus, ClassificationInput input, int childCount)
    {
        bool isCompetingRisks = ContainsAny(
            corpus,
            "first to", "which happens first", "who will be first", "first company", "first country",
            "before the other", "wins the race to", "which occurs first");

        if (isCompetingRisks)
        {
            return new ClassificationResult(
                DomainCategory.Counts,
                ArchetypeSlug.CountsCompetingRisks,
                88,
                "Competing milestones where the first event to occur settles the market.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.CountsDeadline, 58, "Use milestone-before-deadline if tracking a single independent deadline.")]);
        }

        bool isBrackets = ContainsAny(
            corpus,
            "how many", "number of", "count of", "total ", "at least ", "more than ", "fewer than ",
            "between ", "tweets", "posts", "launches", "box office", "mentions")
            || (input.MutuallyExclusive && childCount >= 3)
            || input.ChildMarkets.Any(m => m.FloorStrike.HasValue || m.CapStrike.HasValue);

        if (isBrackets)
        {
            return new ClassificationResult(
                DomainCategory.Counts,
                ArchetypeSlug.CountsBrackets,
                84,
                "Discrete count or volume brackets over a defined observation window.",
                [new AlternativeArchetypeMatchDto(ArchetypeSlug.CountsDeadline, 54, "Use milestone-before-deadline if this is a single yes/no completion event.")]);
        }

        return new ClassificationResult(
            DomainCategory.Counts,
            ArchetypeSlug.CountsDeadline,
            82,
            "Single milestone completion evaluated against a target deadline.",
            [new AlternativeArchetypeMatchDto(ArchetypeSlug.CountsBrackets, 50, "Switch to count brackets if forecasting an integer count range.")]);
    }

    private static int ScoreCategoryHint(string categoryText, params string[] hints)
    {
        if (string.IsNullOrEmpty(categoryText))
        {
            return 0;
        }

        foreach (string hint in hints)
        {
            if (categoryText.Contains(hint, StringComparison.Ordinal))
            {
                return 35;
            }
        }

        return 0;
    }

    private static int CountHits(string corpus, string[] keywords)
    {
        int hits = 0;
        foreach (string kw in keywords)
        {
            if (corpus.Contains(kw, StringComparison.Ordinal))
            {
                hits++;
            }
        }

        return hits;
    }

    private static bool ContainsAny(string corpus, params string[] terms)
    {
        foreach (string term in terms)
        {
            if (corpus.Contains(term, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
