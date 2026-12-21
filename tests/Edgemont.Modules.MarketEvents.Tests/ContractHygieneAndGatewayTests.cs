using System.Net;
using System.Text;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.Modules.MarketEvents.Gateways;
using Edgemont.SharedKernel;
using Xunit;

namespace Edgemont.Modules.MarketEvents.Tests;

public sealed class ContractHygieneAndGatewayTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("initialized", MarketStatus.Closed)]
    [InlineData("unopened", MarketStatus.Closed)]
    [InlineData("determined", MarketStatus.Closed)]
    [InlineData("disputed", MarketStatus.Closed)]
    [InlineData("closed", MarketStatus.Closed)]
    [InlineData("paused", MarketStatus.Closed)]
    [InlineData("inactive", MarketStatus.Closed)]
    [InlineData("", MarketStatus.Closed)]
    [InlineData(null, MarketStatus.Closed)]
    [InlineData("unexpected_state", MarketStatus.Closed)]
    [InlineData("open", MarketStatus.Open)]
    [InlineData("active", MarketStatus.Open)]
    [InlineData("settled", MarketStatus.Settled)]
    [InlineData("finalized", MarketStatus.Settled)]
    [InlineData("resolved", MarketStatus.Settled)]
    public void StrictVenueStatusNeverDefaultsNonTradableStatesToOpen(string? rawStatus, MarketStatus expected)
    {
        MarketStatus mapped = MarketEventEnumExtensions.MapVenueStatus(rawStatus);
        Assert.Equal(expected, mapped);
    }

    [Fact]
    public void KalshiParserEnforcesSlice10HygieneExcludesMveAndPrefersExpectedExpirationTime()
    {
        const string payload = """
        {
          "events": [
            {
              "event_ticker": "KXHIGHNYC-26DEC25",
              "series_ticker": "KXHIGHNYC",
              "title": "NYC High Temperature above 45 degrees",
              "sub_title": "NWS Central Park",
              "category": "Weather",
              "mutually_exclusive": false,
              "fee_type_override": "quadratic",
              "fee_multiplier_override": 0.5,
              "markets": [
                {
                  "ticker": "KXHIGHNYC-26DEC25-T45",
                  "market_type": "binary",
                  "title": "Above 45F",
                  "yes_sub_title": "Above 45F",
                  "no_sub_title": "45F or below",
                  "status": "active",
                  "yes_bid_dollars": "0.5400",
                  "yes_ask_dollars": "0.5600",
                  "no_bid_dollars": "0.4400",
                  "no_ask_dollars": "0.4600",
                  "last_price_dollars": "0.5600",
                  "yes_bid_size_fp": "12.00",
                  "yes_ask_size_fp": "10.00",
                  "volume_fp": "500.00",
                  "volume_24h_fp": "100.00",
                  "open_interest_fp": "250.00",
                  "expected_expiration_time": "2026-12-25T23:00:00Z",
                  "close_time": "2027-01-10T23:00:00Z",
                  "can_close_early": true,
                  "strike_type": "greater",
                  "floor_strike": 45
                },
                {
                  "ticker": "KXHIGHNYC-MVE-PARLAY",
                  "market_type": "binary",
                  "status": "active",
                  "mve_collection_ticker": "KXMVE-BUNDLE",
                  "mve_selected_legs": [{"event_ticker": "A", "market_ticker": "B", "side": "yes"}]
                },
                {
                  "ticker": "KXHIGHNYC-SCALAR",
                  "market_type": "scalar",
                  "status": "active"
                }
              ]
            },
            {
              "event_ticker": "KXINIT-ONLY",
              "series_ticker": "KXINIT",
              "title": "Unopened initialized market",
              "category": "Weather",
              "markets": [
                {
                  "ticker": "KXINIT-1",
                  "market_type": "binary",
                  "status": "initialized",
                  "expected_expiration_time": "2026-12-25T23:00:00Z"
                }
              ]
            }
          ],
          "cursor": ""
        }
        """;

        // Strategy target date is Dec 27, 2026 — before dispute-buffered close_time (Jan 10, 2027),
        // but after expected_expiration_time (Dec 25, 2026), so the event MUST be included!
        DateTimeOffset targetDeadline = new(2026, 12, 27, 23, 59, 59, TimeSpan.Zero);

        var result = KalshiVenueGateway.ParseEventsPage(Encoding.UTF8.GetBytes(payload), targetDeadline);
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Parsed.Count);

        RawVenueEvent weatherEvent = Assert.Single(result.Value.Parsed, e => e.EventTicker == "KXHIGHNYC-26DEC25");
        Assert.Equal(MarketStatus.Open, weatherEvent.Status);
        ChildMarketDto cleanChild = Assert.Single(weatherEvent.ChildMarkets); // MVE parlay & scalar excluded
        Assert.Equal("KXHIGHNYC-26DEC25-T45", cleanChild.MarketTicker);
        Assert.Equal((ushort)5400, cleanChild.YesBidBps);
        Assert.Equal((ushort)5600, cleanChild.YesAskBps);
        Assert.Equal(10.00m, cleanChild.YesAskSizeFp);
        Assert.Equal(560L, cleanChild.TopBookYesAskDepthCents); // $0.56 * 10 = $5.60 = 560 cents
        Assert.Equal(0.5m, cleanChild.FeeMultiplierOverride);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 23, 0, 0, TimeSpan.Zero), weatherEvent.EffectiveResolutionAt);

        RawVenueEvent initializedEvent = Assert.Single(result.Value.Parsed, e => e.EventTicker == "KXINIT-ONLY");
        Assert.Equal(MarketStatus.Closed, initializedEvent.Status); // NEVER Open!
    }

    [Theory]
    [InlineData("http://api.elections.kalshi.com/trade-api/v2/events")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://127.0.0.1/admin")]
    [InlineData("https://localhost/events")]
    [InlineData("https://evil.example.com/events")]
    [InlineData("https://user:pass@api.elections.kalshi.com/trade-api/v2/events")]
    [InlineData("https://api.elections.kalshi.com:8443/trade-api/v2/events")]
    public void SsrfHostAllowlistRejectsUntrustedSchemesIpsAndHosts(string rawUrl)
    {
        Result<Uri> check = VenueHttpHardening.ValidateOutboundUri(new Uri(rawUrl), KalshiVenueGateway.AllowedHosts);
        Assert.True(check.IsFailure);
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("TICKER?inject=1")]
    [InlineData("TICKER/extra")]
    [InlineData("")]
    public void TickerValidationRejectsPathTraversalAndInjection(string ticker)
    {
        Result<string> check = VenueHttpHardening.ValidateTickerSegment(ticker);
        Assert.True(check.IsFailure);
    }

    [Fact]
    public async Task KalshiGatewayRefusesRedirectsTimeoutsOversizedBodiesAndMalformedJson()
    {
        FakeClock clock = new(FixedNow);
        VenueSyncRequest req = new([DomainCategory.Weather], FixedNow.AddDays(10));

        // 1. Redirect refusal
        using (HttpClient redirectClient = new(new StubHttpHandler(_ =>
               {
                   HttpResponseMessage resp = new(HttpStatusCode.Redirect);
                   resp.Headers.Location = new Uri("https://169.254.169.254/latest/meta-data/");
                   return Task.FromResult(resp);
               })))
        {
            KalshiVenueGateway gw = new(redirectClient, clock);
            Result<VenueSyncBatch> res = await gw.FetchScopedEventsAsync(req, TestContext.Current.CancellationToken);
            Assert.True(res.IsFailure);
            Assert.Equal("venue.redirect_refused", res.Error!.Code);
        }

        // 2. Timeout enforcement
        using (HttpClient slowClient = new(new StubHttpHandler(async ct =>
               {
                   await Task.Delay(TimeSpan.FromSeconds(5), ct);
                   return new HttpResponseMessage(HttpStatusCode.OK);
               })))
        {
            KalshiVenueGateway gw = new(slowClient, clock, timeout: TimeSpan.FromMilliseconds(50));
            Result<VenueSyncBatch> res = await gw.FetchScopedEventsAsync(req, TestContext.Current.CancellationToken);
            Assert.True(res.IsFailure);
            Assert.Equal("venue.timeout", res.Error!.Code);
        }

        // 3. Oversized body cap
        using (HttpClient hugeClient = new(new StubHttpHandler(_ =>
               Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
               {
                   Content = new ByteArrayContent(new byte[2048]),
               }))))
        {
            KalshiVenueGateway gw = new(hugeClient, clock, maxResponseBytes: 512);
            Result<VenueSyncBatch> res = await gw.FetchScopedEventsAsync(req, TestContext.Current.CancellationToken);
            Assert.True(res.IsFailure);
            Assert.Equal("venue.response_too_large", res.Error!.Code);
        }

        // 4. Malformed JSON handling
        using (HttpClient badJsonClient = new(new StubHttpHandler(_ =>
               Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
               {
                   Content = new StringContent("{not valid json", Encoding.UTF8, "application/json"),
               }))))
        {
            KalshiVenueGateway gw = new(badJsonClient, clock);
            Result<VenueSyncBatch> res = await gw.FetchScopedEventsAsync(req, TestContext.Current.CancellationToken);
            Assert.True(res.IsFailure);
            Assert.Equal("kalshi.malformed_json", res.Error!.Code);
        }
    }

    [Fact]
    public async Task PolymarketMultiCategoryFanOutDeduplicatesOverlappingEventsAcrossTags()
    {
        FakeClock clock = new(FixedNow);
        int requestCount = 0;

        const string sharedEventJson = """
        [
          {
            "slug": "senate-race-2026",
            "title": "Ohio Senate Special Election Winner",
            "active": true,
            "closed": false,
            "endDate": "2026-12-26T20:00:00Z",
            "markets": [
              {
                "slug": "senate-race-2026-dem",
                "question": "Will the Democratic nominee win?",
                "active": true,
                "closed": false,
                "bestBid": 0.49,
                "bestAsk": 0.51,
                "volume24hr": 12000,
                "liquidityNum": 8500
              }
            ]
          }
        ]
        """;

        using HttpClient client = new(new StubHttpHandler(_ =>
        {
            Interlocked.Increment(ref requestCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sharedEventJson, Encoding.UTF8, "application/json"),
            });
        }));

        PolymarketVenueGateway gw = new(client, clock);
        // Elections fans out to ["politics", "elections"] -> 2 HTTP calls returning the same slug
        Result<VenueSyncBatch> res = await gw.FetchScopedEventsAsync(
            new VenueSyncRequest([DomainCategory.Elections], FixedNow.AddDays(10)),
            TestContext.Current.CancellationToken);

        Assert.True(res.IsSuccess);
        Assert.Equal(2, requestCount);
        Assert.Single(res.Value.Events); // Deduplicated across tags
        Assert.Equal("senate-race-2026", res.Value.Events[0].EventTicker);
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow => utcNow;
    }

    private sealed class StubHttpHandler(Func<CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(cancellationToken);
    }
}
