using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Application;

/// <summary>
/// Per-Strategy in-memory ledger book state protected by a dedicated <see cref="SemaphoreSlim"/>
/// to serialize concurrent mutations on the same Strategy without global contention.
/// </summary>
internal sealed class LedgerBookState : IDisposable
{
    public LedgerBookState(StrategyId strategyId, Currency currency, IReadOnlyList<LedgerAccount> accounts)
    {
        StrategyId = strategyId;
        Currency = currency;
        foreach (LedgerAccount account in accounts)
        {
            Accounts[account.Id] = account;
            if (account.SystemRole.HasValue)
            {
                SystemRoots[account.SystemRole.Value] = account;
            }
        }
    }

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public StrategyId StrategyId { get; }

    public Currency Currency { get; }

    public Dictionary<AccountId, LedgerAccount> Accounts { get; } = [];

    public Dictionary<SystemAccountRole, LedgerAccount> SystemRoots { get; } = [];

    public List<LedgerTransaction> Transactions { get; } = [];

    public Dictionary<LotId, PositionLot> Lots { get; } = [];

    /// <summary>
    /// Computes confirmed (<see cref="SplitStatus.Cleared"/> or <see cref="SplitStatus.Reconciled"/>)
    /// signed minor-unit totals per account, including hierarchical rollups from all descendants.
    /// </summary>
    public Dictionary<AccountId, long> ComputeRolledUpSignedTotals()
    {
        Dictionary<AccountId, long> directTotals = [];
        foreach (AccountId id in Accounts.Keys)
        {
            directTotals[id] = 0L;
        }

        foreach (LedgerTransaction tx in Transactions)
        {
            foreach (LedgerSplit split in tx.Splits)
            {
                if (split.Status is SplitStatus.Cleared or SplitStatus.Reconciled)
                {
                    directTotals[split.AccountId] = checked(directTotals[split.AccountId] + split.SignedAmount.AmountMinor);
                }
            }
        }

        Dictionary<AccountId, long> rolledUp = new(directTotals);
        foreach (KeyValuePair<AccountId, long> kvp in directTotals)
        {
            if (kvp.Value == 0L)
            {
                continue;
            }

            AccountId? parentId = Accounts[kvp.Key].ParentId;
            while (parentId.HasValue)
            {
                rolledUp[parentId.Value] = checked(rolledUp[parentId.Value] + kvp.Value);
                parentId = Accounts[parentId.Value].ParentId;
            }
        }

        return rolledUp;
    }

    /// <summary>Computes exact minor-unit summary balances for this Strategy.</summary>
    public StrategyBalancesDto ComputeBalances()
    {
        Dictionary<AccountId, long> totals = ComputeRolledUpSignedTotals();

        long avail = totals[SystemRoots[SystemAccountRole.AvailableCash].Id];
        long reserve = totals[SystemRoots[SystemAccountRole.ProtectedReserve].Id];
        long openPos = totals[SystemRoots[SystemAccountRole.OpenPositions].Id];
        // Income accounts store credits as negative signed minor units; negate for human-positive display.
        long gains = checked(-totals[SystemRoots[SystemAccountRole.TradingGains].Id]);
        long losses = totals[SystemRoots[SystemAccountRole.TradingLosses].Id];
        long fees = totals[SystemRoots[SystemAccountRole.TradingAndVenueFees].Id];

        long netPnl = checked(gains - losses - fees);
        long equity = checked(avail + reserve + openPos);

        return new StrategyBalancesDto(
            StrategyId,
            Currency,
            new Money(avail, Currency),
            new Money(reserve, Currency),
            new Money(openPos, Currency),
            new Money(gains, Currency),
            new Money(losses, Currency),
            new Money(fees, Currency),
            new Money(netPnl, Currency),
            new Money(equity, Currency));
    }

    /// <summary>Converts a signed account minor-unit total to a natural positive display amount for its kind.</summary>
    public static long ToNaturalDisplayMinor(AccountKind kind, long signedMinor) =>
        kind is AccountKind.Equity or AccountKind.Income ? checked(-signedMinor) : signedMinor;

    public void Dispose() => Gate.Dispose();
}
