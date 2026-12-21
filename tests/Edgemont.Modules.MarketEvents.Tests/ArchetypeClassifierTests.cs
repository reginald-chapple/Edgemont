using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.SharedKernel;
using Xunit;

namespace Edgemont.Modules.MarketEvents.Tests;

public sealed class ArchetypeClassifierTests
{
    [Theory]
    [InlineData("Sports", "KXNBA", "NBA: Boston Celtics vs New York Knicks", "Regular season game", false, 1, DomainCategory.Sports, ArchetypeSlug.SportsH2h)]
    [InlineData("Sports", "KXEPL", "Premier League: Arsenal vs Chelsea 90 minutes draw possible", "3-way regulation result", true, 3, DomainCategory.Sports, ArchetypeSlug.SportsThreeWay)]
    [InlineData("Sports", "KXSB", "Super Bowl Championship Winner", "Tournament field of contenders", true, 6, DomainCategory.Sports, ArchetypeSlug.SportsField)]
    [InlineData("Politics", "KXSEN", "Ohio Senate Special Election Winner", "Single-race general election vote share", false, 1, DomainCategory.Elections, ArchetypeSlug.ElectionsPlurality)]
    [InlineData("Politics", "KXEC", "Presidential Electoral College Map and Swing States", "Multi-state battleground outcome", false, 2, DomainCategory.Elections, ArchetypeSlug.ElectionsMultistate)]
    [InlineData("Politics", "KXPRIM", "Next Party Leader and Primary Nomination Choice", "Multi-candidate nomination field", true, 4, DomainCategory.Elections, ArchetypeSlug.ElectionsChoice)]
    [InlineData("Economics", "KXFOMC", "FOMC Federal Reserve Interest Rate Cut 25 bps", "Central bank policy decision", true, 4, DomainCategory.Macroecon, ArchetypeSlug.MacroPolicyOrdered)]
    [InlineData("Economics", "KXCPI", "US CPI Inflation Year-over-Year Release Brackets", "Bureau of Labor Statistics report", true, 5, DomainCategory.Macroecon, ArchetypeSlug.MacroRangeLadder)]
    [InlineData("Crypto", "KXBTC", "Bitcoin BTC closing price above $100,000 at expiration", "Terminal settlement price", false, 1, DomainCategory.Assets, ArchetypeSlug.AssetsTerminalBrackets)]
    [InlineData("Crypto", "KXBTC", "Will Bitcoin BTC touch $120,000 at any time before April?", "Intraday barrier touch", false, 1, DomainCategory.Assets, ArchetypeSlug.AssetsBarrierTouch)]
    [InlineData("Weather", "KXHIGHNYC", "NYC High Temperature above 45 degrees Fahrenheit", "NWS Central Park daily high", false, 1, DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes)]
    [InlineData("Tech", "KXLAUNCH", "How many orbital rocket launches occur this month?", "Total count of launches", true, 4, DomainCategory.Counts, ArchetypeSlug.CountsBrackets)]
    [InlineData("Tech", "KXSHIP", "Will Starship complete orbital refueling before December 31?", "Single milestone deadline", false, 1, DomainCategory.Counts, ArchetypeSlug.CountsDeadline)]
    [InlineData("Tech", "KXRACE", "Which company will be first to land a commercial crewed craft?", "Which happens first competing milestones", true, 3, DomainCategory.Counts, ArchetypeSlug.CountsCompetingRisks)]
    public void ClassifyCoversAllFourteenArchetypesDeterministically(
        string venueCategory,
        string seriesTicker,
        string title,
        string subTitle,
        bool mutuallyExclusive,
        int childCount,
        DomainCategory expectedDomain,
        ArchetypeSlug expectedArchetype)
    {
        List<ChildMarketDto> children = Enumerable.Range(0, childCount)
            .Select(i => new ChildMarketDto(
                $"{seriesTicker}-{i}",
                $"{title} #{i}",
                $"Option {i}",
                "No",
                MarketStatus.Open,
                4800,
                5100,
                4900,
                5200,
                5000,
                50m,
                50m,
                1000m,
                250m,
                500m,
                2550,
                12_500,
                25_000,
                null,
                null,
                null,
                null,
                false,
                null,
                null,
                null,
                null,
                null,
                null))
            .ToList();

        ClassificationResult result = ArchetypeClassifier.Classify(new ClassificationInput(
            venueCategory,
            seriesTicker,
            $"{seriesTicker}-EV",
            title,
            subTitle,
            mutuallyExclusive,
            children));

        Assert.Equal(expectedDomain, result.Domain);
        Assert.Equal(expectedArchetype, result.Archetype);
        Assert.InRange(result.Confidence, 50, 100);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Fact]
    public void AllFourteenArchetypeSlugsRoundTripCleanly()
    {
        Assert.Equal(14, MarketEventEnumExtensions.AllArchetypes.Count);

        foreach (ArchetypeSlug slug in MarketEventEnumExtensions.AllArchetypes)
        {
            string dbSlug = slug.ToSlug();
            Result<ArchetypeSlug> parsed = MarketEventEnumExtensions.ParseArchetypeSlug(dbSlug);
            Assert.True(parsed.IsSuccess);
            Assert.Equal(slug, parsed.Value);
            Assert.False(string.IsNullOrWhiteSpace(slug.ToDisplayLabel()));
        }
    }
}
