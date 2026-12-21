namespace Edgemont.Host.Middleware;

/// <summary>
/// Attaches hardened browser security headers (<c>Content-Security-Policy</c>, <c>X-Frame-Options</c>,
/// <c>X-Content-Type-Options</c>, <c>Referrer-Policy</c>, <c>Permissions-Policy</c>,
/// <c>Cross-Origin-Opener-Policy</c>, <c>Cross-Origin-Resource-Policy</c>), strips technology
/// fingerprinting headers, enforces <c>Cache-Control: no-store</c> on dynamic workspace responses,
/// and appends <c>Vary: HX-Request</c> on every HTTP response.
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
            headers.Remove("Server");
            headers.Remove("X-Powered-By");
            headers.Remove("X-AspNet-Version");

            headers["X-Frame-Options"] = "DENY";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["X-Permitted-Cross-Domain-Policies"] = "none";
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

            if (!IsStaticAssetPath(context.Request.Path) && !headers.ContainsKey("Cache-Control"))
            {
                headers["Cache-Control"] = "no-store, max-age=0";
            }

            headers.Append("Vary", "HX-Request");
            return Task.CompletedTask;
        });

        return _next(context);
    }

    private static bool IsStaticAssetPath(PathString path) =>
        path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/lib", StringComparison.OrdinalIgnoreCase);
}
