using System.Collections.Concurrent;
using Edgemont.SharedKernel;

namespace Edgemont.Persistence;

/// <summary>
/// Outbound port for private object storage (backed by RustFS S3 in production and an in-memory store in tests)
/// storing raw venue sync snapshots, research imports, and immutable ledger statement archives.
/// </summary>
public interface IArtifactObjectStore
{
    /// <summary>Stores raw bytes under a validated relative <paramref name="objectKey"/>.</summary>
    /// <param name="objectKey">Validated relative key (e.g., <c>venue-sync/kalshi/2026-12-20/batch.json</c>).</param>
    /// <param name="contentType">MIME content type.</param>
    /// <param name="payload">Payload bytes (must not exceed configured maximum size).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Success or a domain validation error.</returns>
    Task<Result> PutBytesAsync(string objectKey, string contentType, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default);

    /// <summary>Retrieves stored bytes for <paramref name="objectKey"/> if present.</summary>
    /// <param name="objectKey">Validated relative key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Stored bytes or a domain error.</returns>
    Task<Result<byte[]>> GetBytesAsync(string objectKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// Strict object-key sanitizer preventing path traversal, leading slashes, backslashes, and control characters.
/// </summary>
public static class ArtifactKeyValidator
{
    /// <summary>Maximum allowed payload size per stored artifact (16 MiB).</summary>
    public const int MaxPayloadBytes = 16 * 1024 * 1024;

    /// <summary>Validates that <paramref name="objectKey"/> is a safe relative S3 key.</summary>
    /// <param name="objectKey">Candidate key.</param>
    /// <returns>Normalized key or a validation error.</returns>
    public static Result<string> Validate(string? objectKey)
    {
        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return Result<string>.Failure(
                DomainError.Validation("storage.empty_key", "Archive key cannot be empty."));
        }

        string trimmed = objectKey.Trim();
        if (trimmed.Length > 512 || trimmed.StartsWith('/') || trimmed.Contains('\\', StringComparison.Ordinal))
        {
            return Result<string>.Failure(
                DomainError.Validation("storage.invalid_key", "Archive key must be a safe relative path."));
        }

        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
            {
                return Result<string>.Failure(
                    DomainError.Validation("storage.control_char", "Archive key contains invalid characters."));
            }
        }

        string[] segments = trimmed.Split('/');
        foreach (string seg in segments)
        {
            if (string.IsNullOrEmpty(seg) || seg is "." or "..")
            {
                return Result<string>.Failure(
                    DomainError.Validation("storage.path_traversal", "Archive key cannot contain empty or parent path segments."));
            }
        }

        return Result<string>.Success(trimmed);
    }
}

/// <summary>
/// Thread-safe in-memory <see cref="IArtifactObjectStore"/> for deterministic unit and HTTP integration tests.
/// </summary>
public sealed class InMemoryArtifactObjectStore : IArtifactObjectStore
{
    private readonly ConcurrentDictionary<string, (string ContentType, byte[] Data)> _objects = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<Result> PutBytesAsync(string objectKey, string contentType, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Result<string> keyCheck = ArtifactKeyValidator.Validate(objectKey);
        if (keyCheck.IsFailure)
        {
            return Task.FromResult(Result.Failure(keyCheck.Error!));
        }

        if (payload.Length > ArtifactKeyValidator.MaxPayloadBytes)
        {
            return Task.FromResult(Result.Failure(
                DomainError.Validation("storage.too_large", "Uploaded file exceeds the maximum allowed size.")));
        }

        _objects[keyCheck.Value] = (contentType, payload.ToArray());
        return Task.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public Task<Result<byte[]>> GetBytesAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Result<string> keyCheck = ArtifactKeyValidator.Validate(objectKey);
        if (keyCheck.IsFailure)
        {
            return Task.FromResult(Result<byte[]>.Failure(keyCheck.Error!));
        }

        if (!_objects.TryGetValue(keyCheck.Value, out (string ContentType, byte[] Data) entry))
        {
            return Task.FromResult(Result<byte[]>.Failure(
                DomainError.NotFound("storage.not_found", "Requested archive was not found.")));
        }

        return Task.FromResult(Result<byte[]>.Success([.. entry.Data]));
    }
}
