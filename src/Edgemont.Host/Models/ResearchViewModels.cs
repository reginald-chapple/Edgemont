using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Research.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Host.Models;

/// <summary>
/// View model for the htmx 4 Playbook Research &amp; File/Note Import assistant panel.
/// </summary>
public sealed record ResearchAssistantViewModel(
    StrategyId StrategyId,
    PlanPickId PickId,
    MarketEventDto MarketEvent,
    IReadOnlyList<ResearchBriefDto> Briefs,
    IReadOnlyList<ResearchAttachmentDto> Attachments,
    string? Notice,
    string? Error);

/// <summary>
/// Strictly typed form input for running a grounded web lookup.
/// </summary>
public sealed class ResearchLookupFormInput
{
    /// <summary>Optional custom search phrase.</summary>
    public string? Query { get; set; }

    /// <summary>Optional scope key (defaults to <c>overview</c>).</summary>
    public string? ScopeKey { get; set; }
}
