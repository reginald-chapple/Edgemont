using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Strategies.Contracts;

namespace Edgemont.Host.Models;

/// <summary>
/// View model for the Strategy-scoped Market Events browser (<c>/strategies/{strategyId}/events</c>)
/// and its htmx 4 partial <c>_EventsPanel</c>.
/// </summary>
public sealed record ScopedEventsPageViewModel(
    StrategyDetailDto Strategy,
    IReadOnlyList<MarketEventDto> Events,
    string? SearchQuery,
    bool IncludePastDeadline,
    string? Notice,
    string? Error,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Strictly typed form input for overriding an event's forecast style.
/// </summary>
public sealed class UpdateEventArchetypeFormInput
{
    /// <summary>Canonical archetype slug, or empty string to reset to automatic matching.</summary>
    public string? ArchetypeSlug { get; set; }
}
