using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Host.Models;

/// <summary>
/// View model for the Strategy Trading Ledger page and its htmx 4 <c>#ledger-panel</c> morph partial.
/// </summary>
public sealed record LedgerPageViewModel(
    StrategyId StrategyId,
    StrategyBalancesDto Balances,
    IReadOnlyList<AccountTreeNodeDto> Accounts,
    IReadOnlyList<LedgerRegisterRowDto> RegisterRows,
    IReadOnlyList<PositionLotDto> Lots,
    string? NoticeMessage = null,
    string? ErrorMessage = null);

/// <summary>
/// Strictly typed form DTO for recording a deposit, withdrawal, or reserve transfer.
/// </summary>
public sealed class CapitalTransferFormInput
{
    /// <summary>Transfer direction.</summary>
    public CapitalTransferKind Kind { get; set; }

    /// <summary>Amount in whole cents (minor units).</summary>
    public long AmountCents { get; set; }

    /// <summary>Plain-English description.</summary>
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Strictly typed form DTO for adding a custom child sub-account under an existing parent account.
/// </summary>
public sealed class CreateSubAccountFormInput
{
    /// <summary>Parent account identifier.</summary>
    public Guid ParentAccountId { get; set; }

    /// <summary>Short account code.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Plain-English sub-account name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional description.</summary>
    public string Description { get; set; } = string.Empty;
}
