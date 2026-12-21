using System.Text.Json;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Gateways;

/// <summary>
/// Hardened Polymarket Gamma + CLOB gateway implementing per-category tag fan-out for multi-category Strategies,
/// cross-tag deduplication, strict binary contract hygiene, and on-demand order-book fetches.
/// </summary>
public sealed class PolymarketVenueGateway : IVenueGateway
{
    /// <summary>Approved HTTPS host allowlist for Polymarket Gamma and CLOB endpoints.</summary>
    public static readonly IReadOnlySet<string> AllowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "gamma-api.polymarket.com",
        "clob.polymarket.com",
    };

    private static readonly Uri DefaultGammaBaseUri = new("https://gamma-api.polymarket.com/");
    private static readonly Uri DefaultClobBaseUri = new("https://clob.polymarket.com/");

    private readonly HttpClient _httpClient;
    private readonly IClock _clock;
    private readonly Uri _gammaBaseUri;
    private readonly Uri _clobBaseUri;
    private readonly TimeSpan _timeout;
    private readonly int _maxResponseBytes;

    /// <summary>
    /// Initializes a new instance of <see cref="PolymarketVenueGateway"/>.
    /// </summary>
    public PolymarketVenueGateway(
        HttpClient httpClient,
        IClock clock,
        Uri? gammaBaseUri = null,
        Uri? clobBaseUri = null,
        TimeSpan? timeout = null,
        int maxResponseBytes = VenueHttpHardening.DefaultMaxResponseBytes)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(clock);

        _httpClient = httpClient;
        _clock = clock;
        _gammaBaseUri = gammaBaseUri ?? DefaultGammaBaseUri;
        _clobBaseUri = clobBaseUri ?? DefaultClobBaseUri;
        _timeout = timeout ?? VenueHttpHardening.DefaultRequestTimeout;
        _maxResponseBytes = maxResponseBytes;
    }

    /// <inheritdoc />
    public MarketVenue Venue => MarketVenue.Polymarket;

    /// <summary>
    /// Maps a <see cref="DomainCategory"/> to Polymarket Gamma <c>tag_slug</c> values for multi-category fan-out.
    /// </summary>
    public static IReadOnlyList<string> GetTagSlugsForCategory(DomainCategory category) => category switch
    {
        DomainCategory.Sports => ["sports"],
        DomainCategory.Elections => ["politics", "elections"],
        DomainCategory.Macroecon => ["economics", "fed"],
        DomainCategory.Assets => ["crypto", "finance"],
        DomainCategory.Weather => ["weather", "science"],
        DomainCategory.Counts => ["tech", "culture"],
        _ => ["politics"],
    };

    /// <inheritdoc />
    public async Task<Result<VenueSyncBatch>> FetchScopedEventsAsync(
        VenueSyncRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        HashSet<string> tagSlugs = new(StringComparer.OrdinalIgnoreCase);
        foreach (DomainCategory category in request.Categories)
        {
            foreach (string slug in GetTagSlugsForCategory(category))
            {
                tagSlugs.Add(slug);
            }
        }

        if (tagSlugs.Count == 0)
        {
            tagSlugs.Add("politics");
        }

        Dictionary<string, RawVenueEvent> deduped = new(StringComparer.OrdinalIgnoreCase);
        List<byte[]> rawPages = [];
        int filteredOut = 0;

        foreach (string tag in tagSlugs.Take(Math.Clamp(request.MaxPages * 2, 1, 12)))
        {
            string relative = $"events?active=true&closed=false&tag_slug={Uri.EscapeDataString(tag)}&limit=100";
            Uri uri = new(_gammaBaseUri, relative);

            Result<byte[]> response = await VenueHttpHardening
                .SendBoundedGetAsync(_httpClient, uri, AllowedHosts, _timeout, _maxResponseBytes, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsFailure)
            {
                return Result<VenueSyncBatch>.Failure(response.Error!);
            }

            rawPages.Add(response.Value);

            Result<(List<RawVenueEvent> Parsed, int Excluded)> parsedTag =
                ParseGammaEvents(response.Value, tag, request.TargetDeadlineUtc);
            if (parsedTag.IsFailure)
            {
                return Result<VenueSyncBatch>.Failure(parsedTag.Error!);
            }

            filteredOut += parsedTag.Value.Excluded;
            foreach (RawVenueEvent ev in parsedTag.Value.Parsed)
            {
                deduped[ev.EventTicker.Trim().ToUpperInvariant()] = ev;
            }
        }

        return Result<VenueSyncBatch>.Success(new VenueSyncBatch(
            MarketVenue.Polymarket,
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

        Uri uri = new(_clobBaseUri, $"book?token_id={Uri.EscapeDataString(tickerCheck.Value)}");
        Result<byte[]> response = await VenueHttpHardening
            .SendBoundedGetAsync(_httpClient, uri, AllowedHosts, _timeout, _maxResponseBytes, cancellationToken)
            .ConfigureAwait(false);

        if (response.IsFailure)
        {
            return Result<OrderBookSnapshotDto>.Failure(response.Error!);
        }

        return ParseClobOrderBook(tickerCheck.Value, response.Value, _clock.UtcNow);
    }

    internal static Result<(List<RawVenueEvent> Parsed, int Excluded)> ParseGammaEvents(
        byte[] jsonBytes,
        string tagSlug,
        DateTimeOffset targetDeadlineUtc)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Result<(List<RawVenueEvent>, int)>.Failure(
                    DomainError.Validation("polymarket.malformed_json", "Unexpected response format from Polymarket."));
            }

            List<RawVenueEvent> parsed = [];
            int excluded = 0;

            foreach (JsonElement evEl in doc.RootElement.EnumerateArray())
            {
                if (evEl.ValueKind != JsonValueKind.Object)
                {
                    excluded++;
                    continue;
                }

                string slug = GetOptionalString(evEl, "slug") ?? GetOptionalString(evEl, "id") ?? string.Empty;
                string title = GetOptionalString(evEl, "title") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(title))
                {
                    excluded++;
                    continue;
                }

                bool eventClosed = GetOptionalBool(evEl, "closed");
                bool eventActive = !evEl.TryGetProperty("active", out JsonElement activeEl) || activeEl.ValueKind == JsonValueKind.True;
                DateTimeOffset? eventEnd = QuoteMath.ParseTimestamp(GetOptionalString(evEl, "endDate"));
                string seriesTicker = GetOptionalString(evEl, "seriesSlug") ?? tagSlug;

                List<ChildMarketDto> children = [];
                if (evEl.TryGetProperty("markets", out JsonElement marketsEl) &&
                    marketsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement mEl in marketsEl.EnumerateArray())
                    {
                        ChildMarketDto? child = TryParseGammaMarket(mEl, eventActive && !eventClosed, eventEnd);
                        if (child is not null)
                        {
                            children.Add(child);
                        }
                    }
                }

                if (children.Count == 0)
                {
                    excluded++;
                    continue;
                }

                MarketStatus eventStatus = eventClosed
                    ? MarketStatus.Closed
                    : children.Any(c => c.Status == MarketStatus.Open)
                        ? MarketStatus.Open
                        : MarketStatus.Closed;

                DateTimeOffset? earliestClose = children
                    .Where(c => c.CloseTime.HasValue)
                    .Select(c => c.CloseTime!.Value)
                    .OrderBy(t => t)
                    .Cast<DateTimeOffset?>()
                    .FirstOrDefault() ?? eventEnd;

                DateTimeOffset? latestClose = children
                    .Where(c => c.CloseTime.HasValue)
                    .Select(c => c.CloseTime!.Value)
                    .OrderByDescending(t => t)
                    .Cast<DateTimeOffset?>()
                    .FirstOrDefault() ?? eventEnd;

                DateTimeOffset? effectiveResolution = children
                    .Where(c => c.EffectiveResolutionAt.HasValue)
                    .Select(c => c.EffectiveResolutionAt!.Value)
                    .OrderBy(t => t)
                    .Cast<DateTimeOffset?>()
                    .FirstOrDefault() ?? eventEnd;

                if (effectiveResolution.HasValue && effectiveResolution.Value > targetDeadlineUtc)
                {
                    excluded++;
                    continue;
                }

                long totalVol24hCents = children.Sum(c => c.Volume24hCents);
                long totalOiCents = children.Sum(c => c.OpenInterestCents);
                long maxDepthCents = children.Max(c => c.TopBookYesAskDepthCents);

                parsed.Add(new RawVenueEvent(
                    MarketVenue.Polymarket,
                    Truncate(slug.Trim(), 128),
                    Truncate(seriesTicker.Trim(), 128),
                    Truncate(tagSlug.Trim(), 120),
                    Truncate(title.Trim(), 320),
                    Truncate((GetOptionalString(evEl, "subtitle") ?? string.Empty).Trim(), 320),
                    children.Count > 1 && GetOptionalBool(evEl, "negRisk"),
                    eventStatus,
                    children,
                    earliestClose,
                    latestClose,
                    effectiveResolution,
                    totalVol24hCents,
                    totalOiCents,
                    maxDepthCents));
            }

            return Result<(List<RawVenueEvent>, int)>.Success((parsed, excluded));
        }
        catch (JsonException)
        {
            return Result<(List<RawVenueEvent>, int)>.Failure(
                DomainError.Validation("polymarket.malformed_json", "Polymarket returned unreadable JSON data."));
        }
    }

    private static ChildMarketDto? TryParseGammaMarket(
        JsonElement mEl,
        bool parentActive,
        DateTimeOffset? eventEnd)
    {
        if (mEl.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string ticker = GetOptionalString(mEl, "slug") ?? GetOptionalString(mEl, "id") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ticker))
        {
            return null;
        }

        bool closed = GetOptionalBool(mEl, "closed");
        bool active = !mEl.TryGetProperty("active", out JsonElement aEl) || aEl.ValueKind == JsonValueKind.True;
        MarketStatus status = (parentActive && active && !closed) ? MarketStatus.Open : MarketStatus.Closed;

        ushort yesAskBps = ParseDecimalPropToBps(mEl, "bestAsk");
        ushort yesBidBps = ParseDecimalPropToBps(mEl, "bestBid");
        ushort lastPriceBps = ParseDecimalPropToBps(mEl, "lastTradePrice");

        if (yesAskBps == 0 && mEl.TryGetProperty("outcomePrices", out JsonElement pricesEl))
        {
            yesAskBps = ParseFirstOutcomePriceBps(pricesEl);
        }

        if (yesBidBps == 0 && yesAskBps > 100)
        {
            yesBidBps = (ushort)(yesAskBps - 100);
        }

        ushort noAskBps = yesBidBps is > 0 and < QuoteMath.MaxBps
            ? (ushort)(QuoteMath.MaxBps - yesBidBps)
            : (ushort)0;
        ushort noBidBps = yesAskBps is > 0 and < QuoteMath.MaxBps
            ? (ushort)(QuoteMath.MaxBps - yesAskBps)
            : (ushort)0;

        decimal vol24hDollars = GetOptionalDecimal(mEl, "volume24hr") ?? 0m;
        decimal liquidityDollars = GetOptionalDecimal(mEl, "liquidityNum") ?? 0m;
        decimal estimatedAskContracts = yesAskBps > 0 && liquidityDollars > 0m
            ? Math.Round(liquidityDollars / (yesAskBps / 10_000m), 2)
            : 0m;

        long vol24hCents = QuoteMath.DollarsToCents(vol24hDollars);
        long oiCents = QuoteMath.DollarsToCents(liquidityDollars);
        long topDepthCents = QuoteMath.DollarsToCents(liquidityDollars);

        DateTimeOffset? endDate = QuoteMath.ParseTimestamp(GetOptionalString(mEl, "endDate")) ?? eventEnd;

        return new ChildMarketDto(
            Truncate(ticker.Trim(), 128),
            Truncate((GetOptionalString(mEl, "question") ?? ticker).Trim(), 240),
            Truncate((GetOptionalString(mEl, "groupItemTitle") ?? "Yes").Trim(), 160),
            "No",
            status,
            yesBidBps,
            yesAskBps,
            noBidBps,
            noAskBps,
            lastPriceBps > 0 ? lastPriceBps : yesAskBps,
            estimatedAskContracts,
            estimatedAskContracts,
            vol24hDollars,
            vol24hDollars,
            liquidityDollars,
            topDepthCents,
            vol24hCents,
            oiCents,
            null,
            endDate,
            endDate,
            endDate,
            false,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    internal static Result<OrderBookSnapshotDto> ParseClobOrderBook(
        string tokenId,
        byte[] jsonBytes,
        DateTimeOffset fetchedAt)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Result<OrderBookSnapshotDto>.Failure(
                    DomainError.Validation("polymarket.malformed_orderbook", "Polymarket order book payload was invalid."));
            }

            List<OrderBookLevelDto> bids = ParseClobLevels(doc.RootElement, "bids")
                .OrderByDescending(l => l.PriceBps)
                .ToList();
            List<OrderBookLevelDto> asks = ParseClobLevels(doc.RootElement, "asks")
                .OrderBy(l => l.PriceBps)
                .ToList();

            return Result<OrderBookSnapshotDto>.Success(new OrderBookSnapshotDto(
                MarketVenue.Polymarket,
                tokenId,
                bids,
                asks,
                [],
                [],
                fetchedAt));
        }
        catch (JsonException)
        {
            return Result<OrderBookSnapshotDto>.Failure(
                DomainError.Validation("polymarket.malformed_orderbook", "Polymarket returned unreadable order book JSON."));
        }
    }

    private static List<OrderBookLevelDto> ParseClobLevels(JsonElement root, string propName)
    {
        List<OrderBookLevelDto> result = [];
        if (!root.TryGetProperty(propName, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            ushort bps = QuoteMath.ParseDollarStringToBps(GetOptionalString(item, "price"));
            decimal size = QuoteMath.ParseNonNegativeDecimal(GetOptionalString(item, "size"));
            if (bps is > 0 and < QuoteMath.MaxBps && size > 0m)
            {
                result.Add(new OrderBookLevelDto(bps, size));
            }
        }

        return result;
    }

    private static ushort ParseFirstOutcomePriceBps(JsonElement pricesEl)
    {
        if (pricesEl.ValueKind == JsonValueKind.Array && pricesEl.GetArrayLength() > 0)
        {
            JsonElement first = pricesEl[0];
            return first.ValueKind == JsonValueKind.String
                ? QuoteMath.ParseDollarStringToBps(first.GetString())
                : first.TryGetDecimal(out decimal d) ? QuoteMath.DollarsToBps(d) : (ushort)0;
        }

        if (pricesEl.ValueKind == JsonValueKind.String)
        {
            string? raw = pricesEl.GetString();
            if (!string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('['))
            {
                try
                {
                    using JsonDocument nested = JsonDocument.Parse(raw);
                    if (nested.RootElement.ValueKind == JsonValueKind.Array && nested.RootElement.GetArrayLength() > 0)
                    {
                        JsonElement first = nested.RootElement[0];
                        return first.ValueKind == JsonValueKind.String
                            ? QuoteMath.ParseDollarStringToBps(first.GetString())
                            : first.TryGetDecimal(out decimal d) ? QuoteMath.DollarsToBps(d) : (ushort)0;
                    }
                }
                catch (JsonException)
                {
                    return 0;
                }
            }
        }

        return 0;
    }

    private static ushort ParseDecimalPropToBps(JsonElement el, string propName)
    {
        decimal? d = GetOptionalDecimal(el, propName);
        return d.HasValue ? QuoteMath.DollarsToBps(d.Value) : (ushort)0;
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
