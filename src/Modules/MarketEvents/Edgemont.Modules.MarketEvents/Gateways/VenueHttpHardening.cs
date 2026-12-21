using System.Net;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Gateways;

/// <summary>
/// SSRF-hardened outbound HTTP helper for external prediction-market venue APIs.
/// Enforces pinned HTTPS host allowlists, rejects IP literals and redirects,
/// enforces strict per-request timeouts, and caps response body reads.
/// </summary>
public static class VenueHttpHardening
{
    /// <summary>Default maximum allowed response payload size per venue HTTP call (4 MiB).</summary>
    public const int DefaultMaxResponseBytes = 4 * 1024 * 1024;

    /// <summary>Default strict per-request timeout for venue HTTP calls.</summary>
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Creates an <see cref="HttpClient"/> configured with <c>AllowAutoRedirect = false</c>
    /// and bounded connection pooling to prevent redirect-based SSRF.
    /// </summary>
    public static HttpClient CreateHardenedHttpClient(TimeSpan? connectTimeout = null)
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan, // Per-request timeouts are enforced explicitly via linked CTS.
        };
    }

    /// <summary>
    /// Validates that <paramref name="uri"/> is an absolute HTTPS URL targeting an explicitly allowlisted host
    /// with no userinfo, no non-default port, and no IP address literal.
    /// </summary>
    public static Result<Uri> ValidateOutboundUri(Uri? uri, IReadOnlySet<string> allowedHosts)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);

        if (uri is null || !uri.IsAbsoluteUri)
        {
            return Result<Uri>.Failure(
                DomainError.Validation("venue.invalid_url", "Venue request URL must be an absolute HTTPS address."));
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return Result<Uri>.Failure(
                DomainError.Validation("venue.insecure_scheme", "Only HTTPS venue endpoints are permitted."));
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return Result<Uri>.Failure(
                DomainError.Validation("venue.userinfo_forbidden", "Venue URLs cannot contain embedded credentials."));
        }

        if (!uri.IsDefaultPort)
        {
            return Result<Uri>.Failure(
                DomainError.Validation("venue.custom_port_forbidden", "Venue URLs must use the standard HTTPS port."));
        }

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ||
            IPAddress.TryParse(uri.Host, out _))
        {
            return Result<Uri>.Failure(
                DomainError.Validation("venue.ip_literal_forbidden", "Direct IP address requests are not permitted."));
        }

        if (!allowedHosts.Contains(uri.Host))
        {
            return Result<Uri>.Failure(
                DomainError.Validation("venue.host_not_allowed", "Venue host is not on the approved allowlist."));
        }

        return Result<Uri>.Success(uri);
    }

    /// <summary>
    /// Validates that a market ticker or token ID is safe to embed in a URL path or query parameter
    /// without path traversal or query injection.
    /// </summary>
    public static Result<string> ValidateTickerSegment(string? ticker)
    {
        if (string.IsNullOrWhiteSpace(ticker))
        {
            return Result<string>.Failure(
                DomainError.Validation("venue.empty_ticker", "Market ticker cannot be empty."));
        }

        string trimmed = ticker.Trim();
        if (trimmed.Length > 128 || trimmed.Contains("..", StringComparison.Ordinal))
        {
            return Result<string>.Failure(
                DomainError.Validation("venue.invalid_ticker", "Market ticker format is invalid."));
        }

        foreach (char c in trimmed)
        {
            bool allowed = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':';
            if (!allowed)
            {
                return Result<string>.Failure(
                    DomainError.Validation("venue.invalid_ticker_char", "Market ticker contains unsupported characters."));
            }
        }

        return Result<string>.Success(trimmed);
    }

    /// <summary>
    /// Issues a hardened GET request to <paramref name="uri"/> with host-allowlist validation,
    /// redirect refusal, strict timeout, and bounded body reading.
    /// </summary>
    public static async Task<Result<byte[]>> SendBoundedGetAsync(
        HttpClient httpClient,
        Uri uri,
        IReadOnlySet<string> allowedHosts,
        TimeSpan timeout,
        int maxResponseBytes = DefaultMaxResponseBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        Result<Uri> uriCheck = ValidateOutboundUri(uri, allowedHosts);
        if (uriCheck.IsFailure)
        {
            return Result<byte[]>.Failure(uriCheck.Error!);
        }

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        using HttpRequestMessage request = new(HttpMethod.Get, uriCheck.Value);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("Edgemont/1.0");

        HttpResponseMessage response;
        try
        {
            response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result<byte[]>.Failure(
                DomainError.Conflict("venue.timeout", "The market venue did not respond in time."));
        }
        catch (HttpRequestException)
        {
            return Result<byte[]>.Failure(
                DomainError.Conflict("venue.unreachable", "Unable to reach the market venue right now."));
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            if (statusCode is >= 300 and <= 399)
            {
                return Result<byte[]>.Failure(
                    DomainError.Validation("venue.redirect_refused", "Unexpected redirect response from market venue was refused."));
            }

            if (!response.IsSuccessStatusCode)
            {
                return Result<byte[]>.Failure(
                    DomainError.Conflict("venue.http_error", $"Market venue returned HTTP {statusCode}."));
            }

            if (response.Content.Headers.ContentLength is long contentLength && contentLength > maxResponseBytes)
            {
                return Result<byte[]>.Failure(
                    DomainError.Validation("venue.response_too_large", "Market venue response exceeded the safety size limit."));
            }

            try
            {
                await using Stream stream = await response.Content
                    .ReadAsStreamAsync(timeoutCts.Token)
                    .ConfigureAwait(false);

                using MemoryStream buffer = new();
                byte[] chunk = new byte[16 * 1024];
                int totalRead = 0;

                while (true)
                {
                    int read = await stream.ReadAsync(chunk, timeoutCts.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    totalRead += read;
                    if (totalRead > maxResponseBytes)
                    {
                        return Result<byte[]>.Failure(
                            DomainError.Validation("venue.response_too_large", "Market venue response exceeded the safety size limit."));
                    }

                    buffer.Write(chunk, 0, read);
                }

                return Result<byte[]>.Success(buffer.ToArray());
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Result<byte[]>.Failure(
                    DomainError.Conflict("venue.timeout", "Timed out while reading data from the market venue."));
            }
        }
    }
}
