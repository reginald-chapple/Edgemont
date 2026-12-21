namespace Edgemont.SharedKernel;

/// <summary>
/// Exhaustive six-domain taxonomy used across Strategies, Market Events, Plans, and Guided Playbooks.
/// </summary>
public enum DomainCategory
{
    /// <summary>Sports matchups, ratings, and score distributions.</summary>
    Sports = 0,

    /// <summary>Elections, polling aggregates, and multi-race outcomes.</summary>
    Elections = 1,

    /// <summary>Macroeconomic indicators, central bank policy, and rate brackets.</summary>
    Macroecon = 2,

    /// <summary>Financial assets, crypto prices, and barrier touch events.</summary>
    Assets = 3,

    /// <summary>Temperature brackets, precipitation, and extreme weather.</summary>
    Weather = 4,

    /// <summary>Event counts, milestones, and deadline completion hazards.</summary>
    Counts = 5,
}

/// <summary>
/// Plain-English display labels and canonical database slug conversions for <see cref="DomainCategory"/>.
/// </summary>
public static class DomainCategoryExtensions
{
    /// <summary>
    /// All six domain categories in canonical display order.
    /// </summary>
    public static readonly IReadOnlyList<DomainCategory> All =
    [
        DomainCategory.Sports,
        DomainCategory.Elections,
        DomainCategory.Macroecon,
        DomainCategory.Assets,
        DomainCategory.Weather,
        DomainCategory.Counts,
    ];

    /// <summary>
    /// Returns the plain-English UI label for <paramref name="category"/>.
    /// </summary>
    /// <param name="category">Domain category.</param>
    /// <returns>Human-readable label.</returns>
    public static string ToDisplayLabel(this DomainCategory category) => category switch
    {
        DomainCategory.Sports => "Sports",
        DomainCategory.Elections => "Elections & Politics",
        DomainCategory.Macroecon => "Macro & Policy",
        DomainCategory.Assets => "Assets & Crypto",
        DomainCategory.Weather => "Weather & Climate",
        DomainCategory.Counts => "Counts & Milestones",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown domain category."),
    };

    /// <summary>
    /// Returns the canonical lowercase database slug for <paramref name="category"/>.
    /// </summary>
    /// <param name="category">Domain category.</param>
    /// <returns>Database slug string.</returns>
    public static string ToSlug(this DomainCategory category) => category switch
    {
        DomainCategory.Sports => "sports",
        DomainCategory.Elections => "elections",
        DomainCategory.Macroecon => "macroecon",
        DomainCategory.Assets => "assets",
        DomainCategory.Weather => "weather",
        DomainCategory.Counts => "counts",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown domain category."),
    };

    /// <summary>
    /// Parses a canonical slug into a <see cref="DomainCategory"/>.
    /// </summary>
    /// <param name="slug">Raw slug string.</param>
    /// <returns>Parsed <see cref="DomainCategory"/> or a domain error.</returns>
    public static Result<DomainCategory> ParseSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return Result<DomainCategory>.Failure(
                DomainError.Validation("category.empty", "Please select at least one category."));
        }

        return slug.Trim().ToLowerInvariant() switch
        {
            "sports" => Result<DomainCategory>.Success(DomainCategory.Sports),
            "elections" => Result<DomainCategory>.Success(DomainCategory.Elections),
            "macroecon" or "macro" => Result<DomainCategory>.Success(DomainCategory.Macroecon),
            "assets" or "crypto" => Result<DomainCategory>.Success(DomainCategory.Assets),
            "weather" or "climate" => Result<DomainCategory>.Success(DomainCategory.Weather),
            "counts" or "milestones" => Result<DomainCategory>.Success(DomainCategory.Counts),
            _ => Result<DomainCategory>.Failure(
                DomainError.Validation("category.unknown", "Unrecognized category selection.")),
        };
    }
}
