using System.Text;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Research.Domain;

/// <summary>
/// Security-focused sanitizer for research citations, uploaded filenames, MIME content types,
/// and traversal-safe UUID object storage keys.
/// </summary>
public static class ResearchSanitizer
{
    /// <summary>Maximum allowed uploaded file or pasted note size (2 MiB).</summary>
    public const int MaxImportBytes = 2 * 1024 * 1024;

    private static readonly Dictionary<string, string> AllowedExtensionsToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".md"] = "text/markdown",
        [".json"] = "application/json",
    };

    private static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text/plain",
        "text/csv",
        "text/markdown",
        "application/json",
        "application/vnd.ms-excel",
        "application/octet-stream",
    };

    /// <summary>
    /// Validates a citation URL strictly to <c>http://</c> or <c>https://</c> with a non-empty host.
    /// Rejects <c>javascript:</c>, <c>data:</c>, <c>file:</c>, <c>vbscript:</c>, and control characters.
    /// </summary>
    public static string? SanitizeCitationUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        string trimmed = rawUrl.Trim();
        if (trimmed.Length > 2048 || trimmed.Any(char.IsControl))
        {
            return null;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    /// <summary>
    /// Strips all directory separators, traversal segments, control characters, and HTML metacharacters
    /// from a client-supplied filename so it can be stored safely as display metadata.
    /// </summary>
    public static string SanitizeDisplayFilename(string? rawFilename)
    {
        if (string.IsNullOrWhiteSpace(rawFilename))
        {
            return "notes.txt";
        }

        // Strip any Unix or Windows path segments explicitly
        string leaf = rawFilename.Trim();
        int lastSlash = Math.Max(leaf.LastIndexOf('/'), leaf.LastIndexOf('\\'));
        if (lastSlash >= 0 && lastSlash + 1 < leaf.Length)
        {
            leaf = leaf[(lastSlash + 1)..];
        }

        StringBuilder sb = new(leaf.Length);
        foreach (char c in leaf)
        {
            if (char.IsControl(c) || c is '<' or '>' or '"' or '\'' or '/' or '\\' or ':')
            {
                continue;
            }

            sb.Append(c);
        }

        string cleaned = sb.ToString().Replace("..", string.Empty, StringComparison.Ordinal).Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "notes.txt";
        }

        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    /// <summary>
    /// Validates the sanitized filename extension and MIME content type against the safe text/data allowlist,
    /// explicitly rejecting active web/script types such as <c>.html</c>, <c>.svg</c>, or <c>.js</c>.
    /// </summary>
    public static Result<(string SafeExtension, string NormalizedMimeType)> ValidateUploadType(
        string sanitizedFilename,
        string? rawContentType)
    {
        string ext = Path.GetExtension(sanitizedFilename);
        if (string.IsNullOrWhiteSpace(ext))
        {
            ext = ".txt";
        }

        if (!AllowedExtensionsToMime.TryGetValue(ext, out string? canonicalMime))
        {
            return Result<(string, string)>.Failure(
                DomainError.Validation(
                    "research.unsupported_file_type",
                    "Only plain text (.txt), CSV (.csv), Markdown (.md), and JSON (.json) files can be imported."));
        }

        if (!string.IsNullOrWhiteSpace(rawContentType))
        {
            string mimeOnly = rawContentType.Split(';', 2)[0].Trim();
            if (!AllowedMimeTypes.Contains(mimeOnly))
            {
                return Result<(string, string)>.Failure(
                    DomainError.Validation(
                        "research.unsupported_content_type",
                        "Unsupported file content type. Please upload plain text, CSV, Markdown, or JSON."));
            }
        }

        return Result<(string, string)>.Success((ext.ToLowerInvariant(), canonicalMime));
    }

    /// <summary>
    /// Constructs a traversal-proof UUID-keyed private object storage path.
    /// Client filenames are never embedded in storage keys.
    /// </summary>
    public static string BuildUuidObjectKey(
        StrategyId strategyId,
        PlanPickId planPickId,
        Guid attachmentId,
        string safeExtension)
    {
        string ext = safeExtension.StartsWith('.') ? safeExtension[1..] : safeExtension;
        return $"research-imports/{strategyId}/{planPickId}/{attachmentId:D}.{ext}";
    }

    /// <summary>Sanitizes and truncates external plain-text snippets or titles.</summary>
    public static string CleanPlainText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        StringBuilder sb = new(Math.Min(raw.Length, maxLength));
        foreach (char c in raw.Trim())
        {
            if (char.IsControl(c) && c != '\n' && c != '\r' && c != '\t')
            {
                continue;
            }

            sb.Append(c is '\r' or '\n' or '\t' ? ' ' : c);
            if (sb.Length >= maxLength)
            {
                break;
            }
        }

        return sb.ToString().Trim();
    }
}
