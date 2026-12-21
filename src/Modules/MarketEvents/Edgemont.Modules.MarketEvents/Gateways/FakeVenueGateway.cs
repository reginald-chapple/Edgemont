using System.Text;
using System.Text.Json;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Gateways;

/// <summary>
/// Deterministic offline <see cref="IVenueGateway"/> serving representative prediction-market events
/// across all six <see cref="DomainCategory"/> domains for local development and automated testing
/// without requiring live external network calls.
/// </summary>
public sealed class FakeVenueGateway : IVenueGateway
{
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="FakeVenueGateway"/> for the specified <paramref name="venue"/>.
    /// </summary>
    public FakeVenueGateway(MarketVenue venue, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Venue = venue;
        _clock = clock;
    }

    /// <inheritdoc />
    public MarketVenue Venue { get; }

    /// <inheritdoc />
    public Task<Result<VenueSyncBatch>> FetchScopedEventsAsync(
        VenueSyncRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = _clock.UtcNow;
        List<RawVenueEvent> catalog = BuildCatalog(now);
        List<RawVenueEvent> inWindow = [];
        int excluded = 0;

        foreach (RawVenueEvent ev in catalog)
        {
            if (ev.EffectiveResolutionAt.HasValue && ev.EffectiveResolutionAt.Value > request.TargetDeadlineUtc)
            {
                excluded++;
                continue;
            }

            inWindow.Add(ev);
        }

        byte[] rawSnapshot = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            venue = Venue.ToSlug(),
            generatedAtUtc = now,
            eventCount = inWindow.Count,
            tickers = inWindow.Select(e => e.EventTicker).ToArray(),
        }));

        return Task.FromResult(Result<VenueSyncBatch>.Success(
            new VenueSyncBatch(Venue, inWindow, excluded, [rawSnapshot])));
    }

    /// <inheritdoc />
    public Task<Result<OrderBookSnapshotDto>> FetchOrderBookAsync(
        string marketTicker,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Result<string> check = VenueHttpHardening.ValidateTickerSegment(marketTicker);
        if (check.IsFailure)
        {
            return Task.FromResult(Result<OrderBookSnapshotDto>.Failure(check.Error!));
        }

        OrderBookSnapshotDto snapshot = new(
            Venue,
            check.Value,
            [new OrderBookLevelDto(5400, 120m), new OrderBookLevelDto(5300, 250m)],
            [new OrderBookLevelDto(5600, 150m), new OrderBookLevelDto(5700, 300m)],
            [new OrderBookLevelDto(4400, 150m), new OrderBookLevelDto(4300, 300m)],
            [new OrderBookLevelDto(4600, 120m), new OrderBookLevelDto(4700, 250m)],
            _clock.UtcNow);

        return Task.FromResult(Result<OrderBookSnapshotDto>.Success(snapshot));
    }

    private List<RawVenueEvent> BuildCatalog(DateTimeOffset now)
    {
        DateTimeOffset soon = now.AddDays(5);
        DateTimeOffset mid = now.AddDays(14);
        DateTimeOffset later = now.AddDays(25);

        if (Venue == MarketVenue.Kalshi)
        {
            return
            [
                MakeSingleBinaryEvent(
                    MarketVenue.Kalshi,
                    "KXHIGHNYC-26DEC25",
                    "KXHIGHNYC",
                    "Weather",
                    "NYC High Temperature above 45 degrees on Dec 25",
                    "Official NWS Central Park daily high",
                    "KXHIGHNYC-26DEC25-T45",
                    "Above 45°F",
                    5200,
                    5500,
                    180m,
                    4200m,
                    9500m,
                    soon),
                MakeSingleBinaryEvent(
                    MarketVenue.Kalshi,
                    "KXFOMC-27JAN",
                    "KXFOMC",
                    "Economics",
                    "FOMC Federal Reserve Interest Rate Cut in January",
                    "25 bps or more rate cut at the January FOMC meeting",
                    "KXFOMC-27JAN-CUT25",
                    "Cut 25+ bps",
                    3800,
                    4100,
                    400m,
                    12_500m,
                    28_000m,
                    mid),
                MakeSingleBinaryEvent(
                    MarketVenue.Kalshi,
                    "KXNBA-BOS-NYK",
                    "KXNBA",
                    "Sports",
                    "NBA: Boston Celtics vs New York Knicks",
                    "Regular season matchup winner",
                    "KXNBA-BOS-NYK-BOS",
                    "Boston Celtics",
                    5800,
                    6100,
                    220m,
                    8900m,
                    14_200m,
                    soon),
                MakeSingleBinaryEvent(
                    MarketVenue.Kalshi,
                    "KXLAUNCH-DEC",
                    "KXLAUNCH",
                    "Tech",
                    "How many orbital rocket launches occur this month?",
                    "Total orbital launches at least 12 before month end",
                    "KXLAUNCH-DEC-12",
                    "12 or more launches",
                    6100,
                    6400,
                    95m,
                    2100m,
                    4800m,
                    later),
            ];
        }

        return
        [
            MakeSingleBinaryEvent(
                MarketVenue.Polymarket,
                "btc-touch-120k-before-q2",
                "crypto-btc",
                "crypto",
                "Will Bitcoin touch $120,000 before April?",
                "Resolves Yes if BTC hits $120k intraday",
                "btc-touch-120k-yes",
                "Touches $120,000",
                4400,
                4700,
                320m,
                24_000m,
                55_000m,
                mid),
            MakeSingleBinaryEvent(
                MarketVenue.Polymarket,
                "senate-special-election-plurality",
                "us-elections",
                "elections",
                "Who wins the upcoming Senate special election?",
                "Single-state general election plurality winner",
                "senate-special-dem",
                "Democratic nominee",
                4900,
                5200,
                260m,
                16_000m,
                31_000m,
                later),
        ];
    }

    private static RawVenueEvent MakeSingleBinaryEvent(
        MarketVenue venue,
        string eventTicker,
        string seriesTicker,
        string venueCategory,
        string title,
        string subTitle,
        string marketTicker,
        string yesLabel,
        ushort yesBidBps,
        ushort yesAskBps,
        decimal askSize,
        decimal vol24hFp,
        decimal oiFp,
        DateTimeOffset expectedExp)
    {
        ushort noBidBps = (ushort)(QuoteMath.MaxBps - yesAskBps);
        ushort noAskBps = (ushort)(QuoteMath.MaxBps - yesBidBps);
        long depthCents = QuoteMath.ComputeNotionalCents(yesAskBps, askSize);
        long volCents = QuoteMath.ComputeNotionalCents(yesAskBps, vol24hFp);
        long oiCents = QuoteMath.ComputeNotionalCents(yesAskBps, oiFp);

        ChildMarketDto child = new(
            marketTicker,
            title,
            yesLabel,
            "No",
            MarketStatus.Open,
            yesBidBps,
            yesAskBps,
            noBidBps,
            noAskBps,
            yesAskBps,
            askSize,
            askSize,
            vol24hFp * 3m,
            vol24hFp,
            oiFp,
            depthCents,
            volCents,
            oiCents,
            expectedExp.AddDays(-30),
            expectedExp.AddDays(2), // dispute buffer
            expectedExp,
            expectedExp,
            true,
            null,
            null,
            null,
            null,
            null,
            null);

        return new RawVenueEvent(
            venue,
            eventTicker,
            seriesTicker,
            venueCategory,
            title,
            subTitle,
            false,
            MarketStatus.Open,
            [child],
            child.CloseTime,
            child.CloseTime,
            expectedExp,
            volCents,
            oiCents,
            depthCents);
    }
}
