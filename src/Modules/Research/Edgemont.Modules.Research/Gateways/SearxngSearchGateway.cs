using System.Text;
using System.Text.Json;
using Edgemont.Modules.Research.Contracts;
using Edgemont.Modules.Research.Domain;

namespace Edgemont.Modules.Research.Gateways;

/// <summary>
/// Result returned by <see cref="ISearchGateway"/> with sanitized citations and offline fallback indicator.
/// </summary>
public sealed record SearchGatewayResult(
    string SummaryText,
    IReadOnlyList<ResearchCitationDto> Citations,
    bool UsedOfflineFallback);

/// <summary>
/// Outbound port for grounded local web search.
/// </summary>
public interface ISearchGateway
{
    /// <summary>
    /// Queries the configured local search endpoint for <paramref name="query"/>,
    /// returning sanitized <c>http://</c>/<c>https://</c> citations or a graceful offline fallback.
    /// </summary>
    Task<SearchGatewayResult> SearchAsync(string query, int maxResults = 5, CancellationToken cancellationToken = default);
}

/// <summary>
/// Hardened local search gateway connecting strictly to a configured base URL with
/// redirect refusal (<c>AllowAutoRedirect = false</c>), strict timeout, bounded response cap,
/// citation URL sanitization, and graceful offline fallback.
/// </summary>
public sealed class SearxngSearchGateway : ISearchGateway
{
    private const int MaxResponseBytes = 512 * 1024;
    private readonly HttpClient _httpClient;
    private readonly Uri? _baseUri;

    /// <summary>Initializes a new instance of <see cref="SearxngSearchGateway"/>.</summary>
    public SearxngSearchGateway(HttpClient httpClient, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;

        string? validated = ResearchSanitizer.SanitizeCitationUrl(baseUrl);
        _baseUri = validated is not null ? new Uri(validated, UriKind.Absolute) : null;
    }

    /// <inheritdoc />
    public async Task<SearchGatewayResult> SearchAsync(
        string query,
        int maxResults = 5,
        CancellationToken cancellationToken = default)
    {
        string cleanQuery = ResearchSanitizer.CleanPlainText(query, 240);
        if (string.IsNullOrWhiteSpace(cleanQuery))
        {
            return new SearchGatewayResult(
                "Enter a search phrase to look up current public information.",
                [],
                UsedOfflineFallback: true);
        }

        if (_baseUri is null)
        {
            return BuildOfflineFallback(cleanQuery);
        }

        try
        {
            Uri endpoint = new(_baseUri, $"search?q={Uri.EscapeDataString(cleanQuery)}&format=json");
            using HttpRequestMessage request = new(HttpMethod.Get, endpoint);
            request.Headers.Accept.ParseAdd("application/json");

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return BuildOfflineFallback(cleanQuery);
            }

            string json = await ReadBoundedStringAsync(response.Content, MaxResponseBytes, timeoutCts.Token)
                .ConfigureAwait(false);

            List<ResearchCitationDto> citations = ParseSanitizedCitations(json, Math.Clamp(maxResults, 1, 10));
            if (citations.Count == 0)
            {
                return new SearchGatewayResult(
                    $"No verified public web citations were returned for \"{cleanQuery}\". You can still enter your own numbers or import notes below.",
                    [],
                    UsedOfflineFallback: false);
            }

            string summary = $"Found {citations.Count} public reference(s) for \"{cleanQuery}\". Review the excerpts below before updating your Playbook inputs.";
            return new SearchGatewayResult(summary, citations, UsedOfflineFallback: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            return BuildOfflineFallback(cleanQuery);
        }
    }

    /// <summary>Parses a search JSON payload and strips any citation whose URL fails strict <c>http://</c>/<c>https://</c> validation.</summary>
    internal static List<ResearchCitationDto> ParseSanitizedCitations(string json, int maxResults)
    {
        List<ResearchCitationDto> results = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (results.Count >= maxResults)
            {
                break;
            }

            string? rawUrl = item.TryGetProperty("url", out JsonElement uEl) && uEl.ValueKind == JsonValueKind.String
                ? uEl.GetString()
                : null;
            string? safeUrl = ResearchSanitizer.SanitizeCitationUrl(rawUrl);
            if (safeUrl is null)
            {
                continue;
            }

            string title = item.TryGetProperty("title", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String
                ? ResearchSanitizer.CleanPlainText(tEl.GetString(), 180)
                : "Public reference";

            string snippet = item.TryGetProperty("content", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String
                ? ResearchSanitizer.CleanPlainText(cEl.GetString(), 320)
                : string.Empty;

            string host = new Uri(safeUrl, UriKind.Absolute).Host;
            results.Add(new ResearchCitationDto(
                Title: string.IsNullOrWhiteSpace(title) ? host : title,
                Url: safeUrl,
                Snippet: snippet,
                SourceName: host));
        }

        return results;
    }

    private static SearchGatewayResult BuildOfflineFallback(string cleanQuery) =>
        new(
            $"Live web lookup is currently unavailable for \"{cleanQuery}\". You can use Auto-Fill Latest Numbers, paste notes, or upload a CSV/text file below.",
            [],
            UsedOfflineFallback: true);

    private static async Task<string> ReadBoundedStringAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream ms = new();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new HttpRequestException("Search response exceeded maximum allowed size.");
            }

            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
