using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Contracts;

/// <summary>
/// Plain-English recommended action produced by a Guided Event Playbook,
/// matching the <c>recommended_action</c> check constraint in migration <c>0006_playbook_forecasts.sql</c>.
/// </summary>
public enum PlaybookAction
{
    /// <summary>Buy YES contracts on the top positive-edge outcome.</summary>
    BuyYes = 0,

    /// <summary>Buy NO contracts on the top positive-edge outcome.</summary>
    BuyNo = 1,

    /// <summary>Split the pick envelope across multiple positive-edge brackets.</summary>
    BracketSplit = 2,

    /// <summary>Small or uncertain edge; monitor price movement before committing capital.</summary>
    Watchlist = 3,

    /// <summary>No positive net edge after fees; skip this event and release its budget envelope.</summary>
    Skip = 4,
}

/// <summary>
/// Lifecycle status of a saved Playbook forecast matching migration <c>0006_playbook_forecasts.sql</c>.
/// </summary>
public enum PlaybookForecastStatus
{
    /// <summary>Forecast has been calculated and saved as a working draft.</summary>
    Draft = 0,

    /// <summary>User confirmed the trade, opening a Ledger position lot and marking the pick entered.</summary>
    Confirmed = 1,

    /// <summary>User skipped the pick and released its unused envelope back to the Strategy.</summary>
    Skipped = 2,
}

/// <summary>
/// Input field presentation type for a Guided Playbook form.
/// </summary>
public enum PlaybookFieldKind
{
    /// <summary>Decimal numeric value.</summary>
    Number = 0,

    /// <summary>Percentage value displayed as 0–100.</summary>
    Percentage = 1,

    /// <summary>Whole number value.</summary>
    WholeNumber = 2,
}

/// <summary>
/// Canonical database slug conversions and plain-English UI display labels for Playbook enums.
/// </summary>
public static class PlaybookEnumExtensions
{
    /// <summary>Returns the canonical database slug for <paramref name="action"/>.</summary>
    public static string ToSlug(this PlaybookAction action) => action switch
    {
        PlaybookAction.BuyYes => "buy_yes",
        PlaybookAction.BuyNo => "buy_no",
        PlaybookAction.BracketSplit => "bracket_split",
        PlaybookAction.Watchlist => "watchlist",
        PlaybookAction.Skip => "skip",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown playbook action."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="action"/>.</summary>
    public static string ToDisplayLabel(this PlaybookAction action) => action switch
    {
        PlaybookAction.BuyYes => "Buy YES",
        PlaybookAction.BuyNo => "Buy NO",
        PlaybookAction.BracketSplit => "Split Across Brackets",
        PlaybookAction.Watchlist => "Watch & Wait",
        PlaybookAction.Skip => "Skip & Release Budget",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown playbook action."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="PlaybookAction"/>.</summary>
    public static Result<PlaybookAction> ParsePlaybookAction(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "buy_yes" => Result<PlaybookAction>.Success(PlaybookAction.BuyYes),
            "buy_no" => Result<PlaybookAction>.Success(PlaybookAction.BuyNo),
            "bracket_split" => Result<PlaybookAction>.Success(PlaybookAction.BracketSplit),
            "watchlist" => Result<PlaybookAction>.Success(PlaybookAction.Watchlist),
            "skip" => Result<PlaybookAction>.Success(PlaybookAction.Skip),
            _ => Result<PlaybookAction>.Failure(
                DomainError.Validation("playbooks.action_unknown", "Unrecognized playbook action.")),
        };

    /// <summary>Returns the canonical database slug for <paramref name="status"/>.</summary>
    public static string ToSlug(this PlaybookForecastStatus status) => status switch
    {
        PlaybookForecastStatus.Draft => "draft",
        PlaybookForecastStatus.Confirmed => "confirmed",
        PlaybookForecastStatus.Skipped => "skipped",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown forecast status."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="status"/>.</summary>
    public static string ToDisplayLabel(this PlaybookForecastStatus status) => status switch
    {
        PlaybookForecastStatus.Draft => "Draft Forecast",
        PlaybookForecastStatus.Confirmed => "Trade Confirmed",
        PlaybookForecastStatus.Skipped => "Skipped",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown forecast status."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="PlaybookForecastStatus"/>.</summary>
    public static Result<PlaybookForecastStatus> ParseForecastStatus(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "draft" => Result<PlaybookForecastStatus>.Success(PlaybookForecastStatus.Draft),
            "confirmed" => Result<PlaybookForecastStatus>.Success(PlaybookForecastStatus.Confirmed),
            "skipped" => Result<PlaybookForecastStatus>.Success(PlaybookForecastStatus.Skipped),
            _ => Result<PlaybookForecastStatus>.Failure(
                DomainError.Validation("playbooks.status_unknown", "Unrecognized playbook forecast status.")),
        };
}
