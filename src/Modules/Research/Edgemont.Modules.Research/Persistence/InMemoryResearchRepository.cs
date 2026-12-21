using System.Collections.Concurrent;
using Edgemont.Modules.Research.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Research.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="IResearchRepository"/> for fast unit and HTTP integration tests.
/// Enforces <c>UNIQUE (market_event_id, scope_key)</c> on briefs identically to migration <c>0007</c>.
/// </summary>
public sealed class InMemoryResearchRepository : IResearchRepository
{
    private readonly ConcurrentDictionary<(MarketEventId EventId, string ScopeKey), ResearchBriefDto> _briefs = new();
    private readonly ConcurrentDictionary<Guid, ResearchAttachmentDto> _attachments = new();

    /// <inheritdoc />
    public Task<ResearchBriefDto> UpsertBriefAsync(ResearchBriefDto brief, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        cancellationToken.ThrowIfCancellationRequested();

        ResearchBriefDto stored = _briefs.AddOrUpdate(
            (brief.MarketEventId, brief.ScopeKey),
            brief,
            (_, existing) => brief with
            {
                BriefId = existing.BriefId,
                CreatedAt = existing.CreatedAt,
            });

        return Task.FromResult(stored);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ResearchBriefDto>> ListBriefsByEventAsync(
        MarketEventId marketEventId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ResearchBriefDto> list = _briefs.Values
            .Where(b => b.MarketEventId == marketEventId)
            .OrderByDescending(b => b.UpdatedAt)
            .ToArray();
        return Task.FromResult(list);
    }

    /// <inheritdoc />
    public Task<ResearchAttachmentDto> InsertAttachmentAsync(
        ResearchAttachmentDto attachment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        cancellationToken.ThrowIfCancellationRequested();
        _attachments[attachment.AttachmentId] = attachment;
        return Task.FromResult(attachment);
    }

    /// <inheritdoc />
    public Task<ResearchAttachmentDto?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_attachments.TryGetValue(attachmentId, out ResearchAttachmentDto? found) ? found : null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ResearchAttachmentDto>> ListAttachmentsByPickAsync(
        PlanPickId planPickId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ResearchAttachmentDto> list = _attachments.Values
            .Where(a => a.PlanPickId == planPickId)
            .OrderByDescending(a => a.CreatedAt)
            .ToArray();
        return Task.FromResult(list);
    }
}
