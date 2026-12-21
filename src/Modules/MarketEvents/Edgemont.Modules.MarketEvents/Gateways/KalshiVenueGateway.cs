using System.Text.Json;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Gateways;

/// <summary>
/// Hardened Kalshi API v2 gateway implementing bounded cursor pagination, Slice 10 contract hygiene
/// (MVE/parlay exclusion, non-binary exclusion, strict status mapping, basis-point quote parsing,
/// <c>expected_expiration_time</c> preference, and fee override capture), and on-demand order-book fetches.
/// </summary>
public sealed class KalshiVenueGateway : IVenueGateway
{
    /// <summary>Approved HTTPS host allowlist for Kalshi endpoints.</summary>
    public static readonly IReadOnlySet<string> AllowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "api.elections.kalshi.com",
        "trading-api.kalshi.com",
    };

    private static readonly Uri DefaultBaseUri = new("https://api.elections.kalshi.com/trade-api/v2/");

    private readonly HttpClient _httpClient;
    private readonly IClock _clock;
    private readonly Uri _baseUri;
    private readonly TimeSpan _timeout;
    private readonly int _maxResponseBytes;

    /// <summary>
    /// Initializes a new instance of <see cref="KalshiVenueGateway"/>.
    /// </summary>
    public KalshiVenueGateway(
        HttpClient httpClient,
        IClock clock,
        Uri? baseUri = null,
        TimeSpan? timeout = null,
        int maxResponseBytes = VenueHttpHardening.DefaultMaxResponseBytes)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(clock);

        _httpClient = httpClient;
        _clock = clock;
        _baseUri = baseUri ?? DefaultBaseUri;
        _timeout = timeout ?? VenueHttpHardening.DefaultRequestTimeout;
        _maxResponseBytes = maxResponseBytes;
    }

    /// <inheritdoc />
    public MarketVenue Venue => MarketVenue.Kalshi;

    /// <inheritdoc />
    public async Task<Result<VenueSyncBatch>> FetchScopedEventsAsync(
        VenueSyncRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        int maxPages = Math.Clamp(request.MaxPages, 1, 10);
        Dictionary<string, RawVenueEvent> deduped = new(StringComparer.OrdinalIgnoreCase);
        List<byte[]> rawPages = [];
        int filteredOut = 0;
        string? cursor = null;

        for (int page = 0; page < maxPages; page++)
        {
            string relative = string.IsNullOrEmpty(cursor)
                ? "events?status=open&with_nested_markets=true&limit=200"
                : $"events?status=open&with_nested_markets=true&limit=200&cursor={Uri.EscapeDataString(cursor)}";

            Uri pageUri = new(_baseUri, relative);
            Result<byte[]> response = await VenueHttpHardening
                .SendBoundedGetAsync(_httpClient, pageUri, AllowedHosts, _timeout, _maxResponseBytes, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsFailure)
            {
                return Result<VenueSyncBatch>.Failure(response.Error!);
            }

            rawPages.Add(response.Value);

            Result<(List<RawVenueEvent> Parsed, int Excluded, string? NextCursor)> parsedPage =
                ParseEventsPage(response.Value, request.TargetDeadlineUtc);
            if (parsedPage.IsFailure)
            {
                return Result<VenueSyncBatch>.Failure(parsedPage.Error!);
            }

            filteredOut += parsedPage.Value.Excluded;
            foreach (RawVenueEvent ev in parsedPage.Value.Parsed)
            {
                deduped[ev.EventTicker.Trim().ToUpperInvariant()] = ev;
            }

            cursor = parsedPage.Value.NextCursor;
            if (string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        return Result<VenueSyncBatch>.Success(new VenueSyncBatch(
            MarketVenue.Kalshi,
            deduped.Values.ToList(),
            filteredOut,
            rawPages));
    }

    /// <inheritdoc />
    public async Task<Result<OrderBookSnapshotDto>> FetchOrderBookAsync(
        string marketTicker,
        CancellationToken cancellationToken = default)
    {
        Result<string> tickerCheck = VenueHttpHardening.ValidateTickerSegment(marketTicker);
        if (tickerCheck.IsFailure)
        {
            return Result<OrderBookSnapshotDto>.Failure(tickerCheck.Error!);
        }

        Uri uri = new(_baseUri, $"markets/{Uri.EscapeDataString(tickerCheck.Value)}/orderbook");
        Result<byte[]> response = await VenueHttpHardening
            .SendBoundedGetAsync(_httpClient, uri, AllowedHosts, _timeout, _maxResponseBytes, cancellationToken)
            .ConfigureAwait(false);

        if (response.IsFailure)
        {
            return Result<OrderBookSnapshotDto>.Failure(response.Error!);
        }

        return ParseOrderBook(tickerCheck.Value, response.Value, _clock.UtcNow);
    }

    internal static Result<(List<RawVenueEvent> Parsed, int Excluded, string? NextCursor)> ParseEventsPage(
        byte[] jsonBytes,
        DateTimeOffset targetDeadlineUtc)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Result<(List<RawVenueEvent>, int, string?)>.Failure(
                    DomainError.Validation("kalshi.malformed_json", "Unexpected response format from Kalshi."));
            }

            string? nextCursor = GetOptionalString(doc.RootElement, "cursor");
            if (!doc.RootElement.TryGetProperty("events", out JsonElement eventsEl) ||
                eventsEl.ValueKind != JsonValueKind.Array)
            {
                return Result<(List<RawVenueEvent>, int, string?)>.Success(([], 0, nextCursor));
            }

            List<RawVenueEvent> parsed = [];
            int excluded = 0;

            foreach (JsonElement evEl in eventsEl.EnumerateArray())
            {
                if (evEl.ValueKind != JsonValueKind.Object)
                {
                    excluded++;
                    continue;
                }

                string eventTicker = GetOptionalString(evEl, "event_ticker") ?? string.Empty;
                string title = GetOptionalString(evEl, "title") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(eventTicker) || string.IsNullOrWhiteSpace(title))
                {
                    excluded++;
                    continue;
                }

                string seriesTicker = GetOptionalString(evEl, "series_ticker") ?? string.Empty;
                string venueCategory = GetOptionalString(evEl, "category") ?? string.Empty;
                string subTitle = GetOptionalString(evEl, "sub_title") ?? string.Empty;
                bool mutuallyExclusive = GetOptionalBool(evEl, "mutually_exclusive");
                DateTimeOffset? eventStrikeDate = QuoteMath.ParseTimestamp(GetOptionalString(evEl, "strike_date"));
                string? eventFeeTypeOverride = GetOptionalString(evEl, "fee_type_override");
                decimal? eventFeeMultiplierOverride = GetOptionalDecimal(evEl, "fee_multiplier_override");

                List<ChildMarketDto> cleanChildren = [];
                if (evEl.TryGetProperty("markets", out JsonElement marketsEl) &&
                    marketsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement mEl in marketsEl.EnumerateArray())
                    {
                        ChildMarketDto? child = TryParseBinaryChildMarket(
                            mEl,
                            eventStrikeDate,
                            eventFeeTypeOverride,
                            eventFeeMultiplierOverride);

                        if (child is not null)
                        {
                            cleanChildren.Add(child);
                        }
                    }
                }

                if (cleanChildren.Count == 0)
                {
                    excluded++;
                    continue;
                }

                // Event status is Open ONLY if at least one clean child contract is strictly Open.
                MarketStatus eventStatus = cleanChildren.Any(c => c.Status == MarketStatus.Open)
                    ? MarketStatus.Open
                    : cleanChildren.All(c => c.Status == MarketStatus.Settled)
                        ? MarketStatus.Settled
                        : MarketStatus.Closed;

                DateTimeOffset? earliestClose = cleanChildren
                    .Where(c => c.CloseTime.HasValue)
                    .Select(c => c.CloseTime!.Value)
                    .OrderBy(t => t)
                    .Cast<DateTimeOffset?>()
                    .FirstOrDefault();

                DateTimeOffset? latestClose = cleanChildren
                    .Where(c => c.CloseTime.HasValue)
                    .Select(c => c.CloseTime!.Value)
                    .OrderByDescending(t => t)
                    .Cast<DateTimeOffset?>()
                    .FirstOrDefault();

                DateTimeOffset? effectiveResolution = cleanChildren
                    .Where(c => c.EffectiveResolutionAt.HasValue)
                    .Select(c => c.EffectiveResolutionAt!.Value)
                    .OrderBy(t => t)
                    .Cast<DateTimeOffset?>()
                    .FirstOrDefault() ?? eventStrikeDate ?? earliestClose;

                // Deadline filtering uses effective_resolution_at (preferring expected_expiration_time over dispute-buffered close_time).
                if (effectiveResolution.HasValue && effectiveResolution.Value > targetDeadlineUtc)
                {
                    excluded++;
                    continue;
                }

                long totalVol24hCents = cleanChildren.Sum(c => c.Volume24hCents);
                long totalOiCents = cleanChildren.Sum(c => c.OpenInterestCents);
                long maxTopBookDepthCents = cleanChildren.Max(c => c.TopBookYesAskDepthCents);

                parsed.Add(new RawVenueEvent(
                    MarketVenue.Kalshi,
                    eventTicker.Trim(),
                    seriesTicker.Trim(),
                    venueCategory.Trim(),
                    Truncate(title.Trim(), 320),
                    Truncate(subTitle.Trim(), 320),
                    mutuallyExclusive,
                    eventStatus,
                    cleanChildren,
                    earliestClose,
                    latestClose,
                    effectiveResolution,
                    totalVol24hCents,
                    totalOiCents,
                    maxTopBookDepthCents));
            }

            return Result<(List<RawVenueEvent>, int, string?)>.Success((parsed, excluded, nextCursor));
        }
        catch (JsonException)
        {
            return Result<(List<RawVenueEvent>, int, string?)>.Failure(
                DomainError.Validation("kalshi.malformed_json", "Kalshi returned unreadable JSON data."));
        }
    }

    private static ChildMarketDto? TryParseBinaryChildMarket(
        JsonElement mEl,
        DateTimeOffset? eventStrikeDate,
        string? eventFeeTypeOverride,
        decimal? eventFeeMultiplierOverride)
    {
        if (mEl.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        // Slice 10 contract hygiene: exclude non-binary markets.
        string? marketType = GetOptionalString(mEl, "market_type");
        if (!string.IsNullOrWhiteSpace(marketType) &&
            !string.Equals(marketType.Trim(), "binary", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Slice 10 contract hygiene: exclude MVE / multi-leg parlay contracts.
        string? mveCollection = GetOptionalString(mEl, "mve_collection_ticker");
        if (!string.IsNullOrWhiteSpace(mveCollection))
        {
            return null;
        }

        if (mEl.TryGetProperty("mve_selected_legs", out JsonElement legsEl) &&
            legsEl.ValueKind == JsonValueKind.Array &&
            legsEl.GetArrayLength() > 0)
        {
            return null;
        }

        string ticker = GetOptionalString(mEl, "ticker") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ticker))
        {
            return null;
        }

        MarketStatus status = MarketEventEnumExtensions.MapVenueStatus(GetOptionalString(mEl, "status"));

        ushort yesBidBps = ParseQuoteBps(mEl, "yes_bid_dollars", "yes_bid");
        ushort yesAskBps = ParseQuoteBps(mEl, "yes_ask_dollars", "yes_ask");
        ushort noBidBps = ParseQuoteBps(mEl, "no_bid_dollars", "no_bid");
        ushort noAskBps = ParseQuoteBps(mEl, "no_ask_dollars", "no_ask");
        ushort lastPriceBps = ParseQuoteBps(mEl, "last_price_dollars", "last_price");

        decimal yesBidSizeFp = ParseFp(mEl, "yes_bid_size_fp", "yes_bid_size");
        decimal yesAskSizeFp = ParseFp(mEl, "yes_ask_size_fp", "yes_ask_size");
        decimal volumeFp = ParseFp(mEl, "volume_fp", "volume");
        decimal volume24hFp = ParseFp(mEl, "volume_24h_fp", "volume_24h");
        decimal openInterestFp = ParseFp(mEl, "open_interest_fp", "open_interest");

        ushort referencePriceBps = lastPriceBps > 0 ? lastPriceBps : yesAskBps > 0 ? yesAskBps : (ushort)5000;
        long topBookYesAskDepthCents = QuoteMath.ComputeNotionalCents(yesAskBps, yesAskSizeFp);
        long volume24hCents = QuoteMath.ComputeNotionalCents(referencePriceBps, volume24hFp);
        long openInterestCents = QuoteMath.ComputeNotionalCents(referencePriceBps, openInterestFp);

        DateTimeOffset? openTime = QuoteMath.ParseTimestamp(GetOptionalString(mEl, "open_time"));
        DateTimeOffset? closeTime = QuoteMath.ParseTimestamp(GetOptionalString(mEl, "close_time"));
        DateTimeOffset? expectedExp = QuoteMath.ParseTimestamp(GetOptionalString(mEl, "expected_expiration_time"));
        DateTimeOffset? effectiveRes = QuoteMath.ResolveEffectiveExpiration(expectedExp, eventStrikeDate, closeTime);
        bool canCloseEarly = GetOptionalBool(mEl, "can_close_early");

        DateTimeOffset? feeWaiverExp = QuoteMath.ParseTimestamp(GetOptionalString(mEl, "fee_waiver_expiration_time"));
        string? strikeType = GetOptionalString(mEl, "strike_type");
        decimal? floorStrike = GetOptionalDecimal(mEl, "floor_strike");
        decimal? capStrike = GetOptionalDecimal(mEl, "cap_strike");

        return new ChildMarketDto(
            ticker.Trim(),
            Truncate((GetOptionalString(mEl, "title") ?? ticker).Trim(), 240),
            Truncate((GetOptionalString(mEl, "yes_sub_title") ?? "Yes").Trim(), 160),
            Truncate((GetOptionalString(mEl, "no_sub_title") ?? "No").Trim(), 160),
            status,
            yesBidBps,
            yesAskBps,
            noBidBps,
            noAskBps,
            lastPriceBps,
            yesBidSizeFp,
            yesAskSizeFp,
            volumeFp,
            volume24hFp,
            openInterestFp,
            topBookYesAskDepthCents,
            volume24hCents,
            openInterestCents,
            openTime,
            closeTime,
            expectedExp,
            effectiveRes,
            canCloseEarly,
            eventFeeTypeOverride,
            eventFeeMultiplierOverride,
            feeWaiverExp,
            strikeType,
            floorStrike,
            capStrike);
    }

    internal static Result<OrderBookSnapshotDto> ParseOrderBook(
        string marketTicker,
        byte[] jsonBytes,
        DateTimeOffset fetchedAt)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonBytes);
            if (!doc.RootElement.TryGetProperty("orderbook", out JsonElement obEl) ||
                obEl.ValueKind != JsonValueKind.Object)
            {
                return Result<OrderBookSnapshotDto>.Failure(
                    DomainError.Validation("kalshi.malformed_orderbook", "Kalshi order book payload was missing expected fields."));
            }

            List<OrderBookLevelDto> yesBids = ParseLevels(obEl, "yes_dollars", "yes");
            List<OrderBookLevelDto> noBids = ParseLevels(obEl, "no_dollars", "no");

            // In Kalshi binary order books, a NO bid at price p corresponds to a YES ask at (10000 - p), and vice versa.
            List<OrderBookLevelDto> yesAsks = noBids
                .Select(l => new OrderBookLevelDto((ushort)(QuoteMath.MaxBps - l.PriceBps), l.SizeContracts))
                .OrderBy(l => l.PriceBps)
                .ToList();

            List<OrderBookLevelDto> noAsks = yesBids
                .Select(l => new OrderBookLevelDto((ushort)(QuoteMath.MaxBps - l.PriceBps), l.SizeContracts))
                .OrderBy(l => l.PriceBps)
                .ToList();

            return Result<OrderBookSnapshotDto>.Success(new OrderBookSnapshotDto(
                MarketVenue.Kalshi,
                marketTicker,
                yesBids.OrderByDescending(l => l.PriceBps).ToList(),
                yesAsks,
                noBids.OrderByDescending(l => l.PriceBps).ToList(),
                noAsks,
                fetchedAt));
        }
        catch (JsonException)
        {
            return Result<OrderBookSnapshotDto>.Failure(
                DomainError.Validation("kalshi.malformed_orderbook", "Kalshi returned unreadable order book JSON."));
        }
    }

    private static List<OrderBookLevelDto> ParseLevels(JsonElement obEl, string dollarArrayName, string centArrayName)
    {
        List<OrderBookLevelDto> levels = [];
        if (obEl.TryGetProperty(dollarArrayName, out JsonElement dollarsEl) && dollarsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement pair in dollarsEl.EnumerateArray())
            {
                if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() >= 2)
                {
                    ushort bps = pair[0].ValueKind == JsonValueKind.String
                        ? QuoteMath.ParseDollarStringToBps(pair[0].GetString())
                        : pair[0].TryGetDecimal(out decimal d) ? QuoteMath.DollarsToBps(d) : (ushort)0;
                    decimal size = pair[1].ValueKind == JsonValueKind.String
                        ? QuoteMath.ParseNonNegativeDecimal(pair[1].GetString())
                        : pair[1].TryGetDecimal(out decimal s) ? Math.Max(0m, s) : 0m;

                    if (bps is > 0 and < QuoteMath.MaxBps && size > 0m)
                    {
                        levels.Add(new OrderBookLevelDto(bps, size));
                    }
                }
            }

            return levels;
        }

        if (obEl.TryGetProperty(centArrayName, out JsonElement centsEl) && centsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement pair in centsEl.EnumerateArray())
            {
                if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() >= 2 &&
                    pair[0].TryGetInt32(out int cents) &&
                    pair[1].TryGetDecimal(out decimal size) &&
                    cents is > 0 and < 100 && size > 0m)
                {
                    levels.Add(new OrderBookLevelDto(QuoteMath.CentsToBps(cents), size));
                }
            }
        }

        return levels;
    }

    private static ushort ParseQuoteBps(JsonElement el, string dollarProp, string centProp)
    {
        if (el.TryGetProperty(dollarProp, out JsonElement dEl))
        {
            if (dEl.ValueKind == JsonValueKind.String)
            {
                return QuoteMath.ParseDollarStringToBps(dEl.GetString());
            }

            if (dEl.ValueKind == JsonValueKind.Number && dEl.TryGetDecimal(out decimal dec))
            {
                return QuoteMath.DollarsToBps(dec);
            }
        }

        if (el.TryGetProperty(centProp, out JsonElement cEl) &&
            cEl.ValueKind == JsonValueKind.Number &&
            cEl.TryGetInt32(out int cents))
        {
            return QuoteMath.CentsToBps(cents);
        }

        return 0;
    }

    private static decimal ParseFp(JsonElement el, string fpProp, string numProp)
    {
        if (el.TryGetProperty(fpProp, out JsonElement fpEl))
        {
            if (fpEl.ValueKind == JsonValueKind.String)
            {
                return QuoteMath.ParseNonNegativeDecimal(fpEl.GetString());
            }

            if (fpEl.ValueKind == JsonValueKind.Number && fpEl.TryGetDecimal(out decimal d))
            {
                return Math.Max(0m, d);
            }
        }

        if (el.TryGetProperty(numProp, out JsonElement numEl) &&
            numEl.ValueKind == JsonValueKind.Number &&
            numEl.TryGetDecimal(out decimal n))
        {
            return Math.Max(0m, n);
        }

        return 0m;
    }

    private static string? GetOptionalString(JsonElement el, string name) =>
        el.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetOptionalBool(JsonElement el, string name) =>
        el.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.True;

    private static decimal? GetOptionalDecimal(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out decimal d))
        {
            return d;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..maxLen];
}
