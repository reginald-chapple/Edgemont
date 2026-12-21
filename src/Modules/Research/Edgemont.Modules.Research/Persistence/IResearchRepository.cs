using Edgemont.Modules.Research.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Research.Persistence;

/// <summary>
/// Persistence abstraction for <c>research_briefs</c> and <c>research_attachments</c>
/// mapped to migration <c>0007_research_briefs.sql</c>.
/// </summary>
public interface IResearchRepository
{
    /// <summary>Atomically inserts or updates a cached research brief keyed by <c>(market_event_id, scope_key)</c>.</summary>
    Task<ResearchBriefDto> UpsertBriefAsync(ResearchBriefDto brief, CancellationToken cancellationToken = default);

    /// <summary>Lists cached research briefs for <paramref name="marketEventId"/> ordered by most recently updated.</summary>
    Task<IReadOnlyList<ResearchBriefDto>> ListBriefsByEventAsync(MarketEventId marketEventId, CancellationToken cancellationToken = default);

    /// <summary>Inserts an immutable research attachment metadata record.</summary>
    Task<ResearchAttachmentDto> InsertAttachmentAsync(ResearchAttachmentDto attachment, CancellationToken cancellationToken = default);

    /// <summary>Retrieves a single research attachment by its identifier.</summary>
    Task<ResearchAttachmentDto?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default);

    /// <summary>Lists research attachments for <paramref name="planPickId"/> ordered by most recently created.</summary>
    Task<IReadOnlyList<ResearchAttachmentDto>> ListAttachmentsByPickAsync(PlanPickId planPickId, CancellationToken cancellationToken = default);
}
