using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Research.Contracts;

/// <summary>
/// Validated external research citation attached to a brief or auto-fill result.
/// <see cref="Url"/> is strictly validated to <c>http://</c> or <c>https://</c> schemes.
/// </summary>
/// <param name="Title">Plain-text citation title.</param>
/// <param name="Url">Validated <c>http://</c> or <c>https://</c> URL.</param>
/// <param name="Snippet">Plain-text excerpt from the source.</param>
/// <param name="SourceName">Human-readable source or domain name.</param>
public sealed record ResearchCitationDto(
    string Title,
    string Url,
    string Snippet,
    string SourceName);

/// <summary>
/// Persisted grounded research brief cached per <c>(market_event_id, scope_key)</c>
/// in migration <c>0007_research_briefs.sql</c>.
/// </summary>
public sealed record ResearchBriefDto(
    Guid BriefId,
    StrategyId StrategyId,
    MarketEventId MarketEventId,
    string ScopeKey,
    string QueryText,
    string SummaryText,
    string? SuggestedValue,
    IReadOnlyList<ResearchCitationDto> Sources,
    bool UsedOfflineFallback,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Persisted metadata for an imported note or file archived under a UUID-keyed private storage path.
/// </summary>
public sealed record ResearchAttachmentDto(
    Guid AttachmentId,
    StrategyId StrategyId,
    MarketEventId MarketEventId,
    PlanPickId PlanPickId,
    string ObjectKey,
    string OriginalFilename,
    string ContentType,
    long SizeBytes,
    IReadOnlyDictionary<string, double> ParsedValues,
    DateTimeOffset CreatedAt);

/// <summary>
/// Structured public data auto-fill result containing suggested numeric inputs for a Playbook.
/// </summary>
public sealed record AutoFillResultDto(
    MarketEventId MarketEventId,
    ArchetypeSlug Archetype,
    IReadOnlyDictionary<string, double> SuggestedInputs,
    string SummaryText,
    IReadOnlyList<ResearchCitationDto> Sources,
    bool UsedOfflineFallback);

/// <summary>
/// Request to run a grounded local web search for a Playbook event or field.
/// </summary>
/// <param name="StrategyId">Owning Strategy identifier.</param>
/// <param name="MarketEventId">Target market event identifier.</param>
/// <param name="ScopeKey">Logical scope key (for example, <c>"overview"</c> or a Playbook field key).</param>
/// <param name="CustomQuery">Optional user-refined search query.</param>
public sealed record SearchResearchRequest(
    StrategyId StrategyId,
    MarketEventId MarketEventId,
    string ScopeKey = "overview",
    string? CustomQuery = null);

/// <summary>
/// Request to import pasted research notes or a safe uploaded file (<c>.txt</c>, <c>.csv</c>, <c>.md</c>, <c>.json</c>),
/// archive the raw content in private object storage, and extract numeric Playbook fields.
/// </summary>
public sealed record ImportNotesOrFileRequest(
    StrategyId StrategyId,
    MarketEventId MarketEventId,
    PlanPickId PlanPickId,
    string? FileName,
    string? ContentType,
    ReadOnlyMemory<byte> FileBytes,
    string? PastedNotes);

/// <summary>
/// Public cross-module port for the Grounded Playbook Research &amp; File/Note Imports bounded context.
/// </summary>
public interface IResearchModule
{
    /// <summary>
    /// Runs a grounded local web lookup for the event, sanitizes all returned citations to
    /// <c>http://</c>/<c>https://</c>, falls back gracefully when offline, and atomically caches the brief.
    /// </summary>
    Task<Result<ResearchBriefDto>> LookUpCurrentDataAsync(
        SearchResearchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes grounded public-data auto-fill suggestions for the event's forecasting Playbook.
    /// </summary>
    Task<Result<AutoFillResultDto>> AutoFillLatestNumbersAsync(
        StrategyId strategyId,
        MarketEventId marketEventId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates and sanitizes an uploaded file or pasted notes, archives the raw payload under a
    /// traversal-safe UUID object key, extracts matching Playbook numeric values, and persists metadata.
    /// </summary>
    Task<Result<ResearchAttachmentDto>> ImportNotesOrFileAsync(
        ImportNotesOrFileRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Lists cached research briefs for <paramref name="marketEventId"/> ordered by most recently updated.</summary>
    Task<Result<IReadOnlyList<ResearchBriefDto>>> ListBriefsForEventAsync(
        MarketEventId marketEventId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists archived research attachments for <paramref name="planPickId"/> ordered by most recently created.</summary>
    Task<Result<IReadOnlyList<ResearchAttachmentDto>>> ListAttachmentsForPickAsync(
        PlanPickId planPickId,
        CancellationToken cancellationToken = default);

    /// <summary>Reads the raw archived bytes for a previously imported attachment from private object storage.</summary>
    Task<Result<byte[]>> ReadArchivedAttachmentAsync(
        Guid attachmentId,
        CancellationToken cancellationToken = default);
}
