namespace Edgemont.Host.Middleware;

/// <summary>
/// Attaches hardened browser security headers (<c>Content-Security-Policy</c>, <c>X-Frame-Options</c>,
/// <c>X-Content-Type-Options</c>, <c>Referrer-Policy</c>) and <c>Vary: HX-Request</c> on every HTTP response.
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    /// <summary>
    /// Initializes a new instance of <see cref="SecurityHeadersMiddleware"/>.
    /// </summary>
    /// <param name="next">Next middleware in the ASP.NET Core pipeline.</param>
    public SecurityHeadersMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>
    /// Writes defensive security and hypermedia caching headers before invoking the downstream pipeline.
    /// </summary>
    /// <param name="context">Current HTTP context.</param>
    /// <returns>Completion task.</returns>
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.OnStarting(() =>
        {
            IHeaderDictionary headers = context.Response.Headers;
            headers["X-Frame-Options"] = "DENY";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Content-Security-Policy"] =
                "default-src 'self'; " +
                "script-src 'self' https://cdn.jsdelivr.net; " +
                "style-src 'self' https://cdn.jsdelivr.net; " +
                "img-src 'self' data:; " +
                "font-src 'self' https://cdn.jsdelivr.net; " +
                "connect-src 'self'; " +
                "frame-ancestors 'none'; " +
                "base-uri 'self'; " +
                "form-action 'self'";
            headers.Append("Vary", "HX-Request");
            return Task.CompletedTask;
        });

        return _next(context);
    }
}
