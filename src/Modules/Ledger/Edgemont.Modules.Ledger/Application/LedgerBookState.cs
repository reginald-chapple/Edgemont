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
    public LedgerBookState(LedgerBook book, IReadOnlyList<LedgerAccount> accounts)
    {
        Book = book;
        foreach (LedgerAccount account in accounts)
        {
            Accounts[account.Id] = account;
            if (account.SystemRole.HasValue)
            {
                SystemRoots[account.SystemRole.Value] = account;
                SystemRootIds[account.SystemRole.Value] = account.Id;
            }
        }
    }

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public LedgerBook Book { get; }

    public StrategyId StrategyId => Book.Id;

    public Currency Currency => Book.Currency;

    public Dictionary<AccountId, LedgerAccount> Accounts { get; } = [];

    public Dictionary<SystemAccountRole, LedgerAccount> SystemRoots { get; } = [];

    public Dictionary<SystemAccountRole, AccountId> SystemRootIds { get; } = [];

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
        Dictionary<SystemAccountRole, long> roleTotals = [];
        foreach (KeyValuePair<SystemAccountRole, AccountId> kvp in SystemRootIds)
        {
            roleTotals[kvp.Key] = totals[kvp.Value];
        }

        return LedgerBook.ComputeBalances(StrategyId, Currency, roleTotals);
    }

    public void Dispose() => Gate.Dispose();
}
