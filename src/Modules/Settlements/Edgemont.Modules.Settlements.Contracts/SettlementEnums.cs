using Edgemont.SharedKernel;

namespace Edgemont.Modules.Settlements.Contracts;

/// <summary>
/// Lifecycle status of an idempotent event-deadline settlement matching migration <c>0008_settlement_events.sql</c>.
/// </summary>
public enum SettlementStatus
{
    /// <summary>Settlement preview is staged pending user confirmation.</summary>
    Staged = 0,

    /// <summary>Settlement is confirmed and posted to the Trading Ledger.</summary>
    Confirmed = 1,
}

/// <summary>
/// Canonical database slug conversions and plain-English labels for Settlement enums.
/// </summary>
public static class SettlementEnumExtensions
{
    /// <summary>Returns the canonical database slug for <paramref name="status"/>.</summary>
    public static string ToSlug(this SettlementStatus status) => status switch
    {
        SettlementStatus.Staged => "staged",
        SettlementStatus.Confirmed => "confirmed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown settlement status."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="status"/>.</summary>
    public static string ToDisplayLabel(this SettlementStatus status) => status switch
    {
        SettlementStatus.Staged => "Pending Confirmation",
        SettlementStatus.Confirmed => "Confirmed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown settlement status."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="SettlementStatus"/>.</summary>
    public static Result<SettlementStatus> ParseSettlementStatus(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "staged" => Result<SettlementStatus>.Success(SettlementStatus.Staged),
            "confirmed" => Result<SettlementStatus>.Success(SettlementStatus.Confirmed),
            _ => Result<SettlementStatus>.Failure(
                DomainError.Validation("settlements.status_unknown", "Unrecognized settlement status.")),
        };
}
