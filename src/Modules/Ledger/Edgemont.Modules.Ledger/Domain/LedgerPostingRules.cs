using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Domain;

/// <summary>
/// Pure double-entry split builders shared by <c>InMemoryLedgerRepository</c> and <c>PostgresLedgerRepository</c>
/// so both storage engines obey identical exact minor-unit accounting rules with zero divergence.
/// </summary>
internal static class LedgerPostingRules
{
    public static DomainError BookNotFound() =>
        DomainError.NotFound("ledger.book_not_found", "No trading ledger exists for this strategy yet.");

    /// <summary>
    /// Builds the balanced splits for an early trade sale or deadline settlement exit.
    /// Guarantees <c>SUM(amount_minor) == 0</c> across Open Positions, Available Cash, Fees, and Gains/Losses.
    /// </summary>
    public static List<LedgerSplit> BuildExitSplits(
        Currency currency,
        IReadOnlyDictionary<SystemAccountRole, AccountId> systemRootIds,
        LotId lotId,
        long retiredBasisMinor,
        long netCashMinor,
        long feeMinor,
        long grossPnlMinor,
        SplitStatus status,
        string label)
    {
        List<LedgerSplit> splits =
        [
            new(Guid.CreateVersion7(), systemRootIds[SystemAccountRole.OpenPositions], lotId, new Money(-retiredBasisMinor, currency), status, $"{label} retired cost basis"),
        ];

        if (netCashMinor != 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                systemRootIds[SystemAccountRole.AvailableCash],
                lotId,
                new Money(netCashMinor, currency),
                status,
                $"{label} net cash proceeds"));
        }

        if (feeMinor > 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                systemRootIds[SystemAccountRole.TradingAndVenueFees],
                lotId,
                new Money(feeMinor, currency),
                status,
                $"{label} venue fee"));
        }

        if (grossPnlMinor > 0)
        {
            // Income accounts store inflows as negative signed minor units.
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                systemRootIds[SystemAccountRole.TradingGains],
                lotId,
                new Money(-grossPnlMinor, currency),
                status,
                $"{label} realized gain"));
        }
        else if (grossPnlMinor < 0)
        {
            // Expense accounts store outflows as positive signed minor units.
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                systemRootIds[SystemAccountRole.TradingLosses],
                lotId,
                new Money(checked(-grossPnlMinor), currency),
                status,
                $"{label} realized loss"));
        }

        return splits;
    }

    /// <summary>
    /// Validates and builds the balanced transaction for a deposit, withdrawal, or reserve transfer.
    /// </summary>
    public static Result<LedgerTransaction> BuildCapitalTransferTransaction(
        StrategyId strategyId,
        Currency currency,
        IReadOnlyDictionary<SystemAccountRole, AccountId> systemRootIds,
        StrategyBalancesDto balances,
        CapitalTransferRequest request,
        DateTimeOffset postedAt)
    {
        if (request.Amount.Currency != currency || request.Amount.AmountMinor <= 0)
        {
            return Result<LedgerTransaction>.Failure(
                DomainError.Validation("ledger.invalid_amount", "Transfer amount must be positive and match the strategy currency."));
        }

        long amt = request.Amount.AmountMinor;
        AccountId availId = systemRootIds[SystemAccountRole.AvailableCash];
        AccountId reserveId = systemRootIds[SystemAccountRole.ProtectedReserve];
        AccountId depositsId = systemRootIds[SystemAccountRole.Deposits];
        AccountId withdrawalsId = systemRootIds[SystemAccountRole.Withdrawals];

        LedgerEntryKind entryKind;
        LedgerSplit[] splits;

        switch (request.Kind)
        {
            case CapitalTransferKind.DepositToAvailableCash:
                entryKind = LedgerEntryKind.Deposit;
                splits =
                [
                    new(Guid.CreateVersion7(), availId, null, new Money(amt, currency), SplitStatus.Cleared, "Cash deposit"),
                    new(Guid.CreateVersion7(), depositsId, null, new Money(-amt, currency), SplitStatus.Cleared, "External deposit"),
                ];
                break;

            case CapitalTransferKind.WithdrawFromAvailableCash:
                if (amt > balances.AvailableCash.AmountMinor)
                {
                    return Result<LedgerTransaction>.Failure(
                        DomainError.Conflict("ledger.insufficient_cash", "Withdrawal exceeds your free Available Cash. Protected Reserve cannot be withdrawn directly."));
                }

                entryKind = LedgerEntryKind.Withdrawal;
                splits =
                [
                    new(Guid.CreateVersion7(), availId, null, new Money(-amt, currency), SplitStatus.Cleared, "Cash withdrawal"),
                    new(Guid.CreateVersion7(), withdrawalsId, null, new Money(amt, currency), SplitStatus.Cleared, "External withdrawal"),
                ];
                break;

            case CapitalTransferKind.MoveCashToReserve:
                if (amt > balances.AvailableCash.AmountMinor)
                {
                    return Result<LedgerTransaction>.Failure(
                        DomainError.Conflict("ledger.insufficient_cash", "Not enough free Available Cash to increase your Protected Reserve by that amount."));
                }

                entryKind = LedgerEntryKind.ReserveTransfer;
                splits =
                [
                    new(Guid.CreateVersion7(), availId, null, new Money(-amt, currency), SplitStatus.Cleared, "Moved to protected reserve"),
                    new(Guid.CreateVersion7(), reserveId, null, new Money(amt, currency), SplitStatus.Cleared, "Added to protected reserve"),
                ];
                break;

            case CapitalTransferKind.ReleaseReserveToCash:
                if (amt > balances.ProtectedReserve.AmountMinor)
                {
                    return Result<LedgerTransaction>.Failure(
                        DomainError.Conflict("ledger.insufficient_reserve", "Amount exceeds your current Protected Reserve."));
                }

                entryKind = LedgerEntryKind.ReserveTransfer;
                splits =
                [
                    new(Guid.CreateVersion7(), reserveId, null, new Money(-amt, currency), SplitStatus.Cleared, "Released from protected reserve"),
                    new(Guid.CreateVersion7(), availId, null, new Money(amt, currency), SplitStatus.Cleared, "Returned to available cash"),
                ];
                break;

            default:
                return Result<LedgerTransaction>.Failure(
                    DomainError.Validation("ledger.invalid_transfer_kind", "Unsupported transfer type."));
        }

        return LedgerTransaction.Create(
            strategyId,
            currency,
            entryKind,
            request.Description,
            postedAt,
            splits);
    }

    /// <summary>
    /// Validates and builds the opening trade transaction and its anchored <see cref="PositionLot"/>.
    /// </summary>
    public static Result<(LedgerTransaction Transaction, PositionLot Lot)> BuildTradeOpen(
        StrategyId strategyId,
        Currency currency,
        IReadOnlyDictionary<SystemAccountRole, AccountId> systemRootIds,
        StrategyBalancesDto balances,
        RecordTradeOpenRequest request,
        DateTimeOffset postedAt)
    {
        if (request.UnitCost.Currency != currency || request.Fee.Currency != currency || request.Fee.AmountMinor < 0)
        {
            return Result<(LedgerTransaction, PositionLot)>.Failure(
                DomainError.Validation("ledger.invalid_trade_money", "Trade price and fee must use the strategy currency with a non-negative fee."));
        }

        if (request.Contracts <= 0 || request.UnitCost.AmountMinor <= 0)
        {
            return Result<(LedgerTransaction, PositionLot)>.Failure(
                DomainError.Validation("ledger.invalid_trade_qty", "Contracts and contract price must be positive."));
        }

        long principalMinor;
        long totalCashOutMinor;
        try
        {
            principalMinor = checked(request.Contracts * request.UnitCost.AmountMinor);
            totalCashOutMinor = checked(principalMinor + request.Fee.AmountMinor);
        }
        catch (OverflowException)
        {
            return Result<(LedgerTransaction, PositionLot)>.Failure(
                DomainError.Validation("ledger.trade_overflow", "Total trade cost exceeds the supported range."));
        }

        if (totalCashOutMinor > balances.AvailableCash.AmountMinor)
        {
            return Result<(LedgerTransaction, PositionLot)>.Failure(
                DomainError.Conflict("ledger.insufficient_cash", "This trade exceeds your Available Cash. Your Protected Reserve stays untouched."));
        }

        AccountId availId = systemRootIds[SystemAccountRole.AvailableCash];
        AccountId openPosId = systemRootIds[SystemAccountRole.OpenPositions];
        AccountId feesId = systemRootIds[SystemAccountRole.TradingAndVenueFees];

        TransactionId txId = TransactionId.New();
        Result<PositionLot> lotResult = PositionLot.Open(
            strategyId,
            openPosId,
            currency,
            request.MarketEventId,
            request.OptionTicker,
            request.Side,
            request.Contracts,
            request.UnitCost,
            txId);

        if (lotResult.IsFailure)
        {
            return Result<(LedgerTransaction, PositionLot)>.Failure(lotResult.Error!);
        }

        PositionLot lot = lotResult.Value;
        List<LedgerSplit> splits =
        [
            new(Guid.CreateVersion7(), availId, null, new Money(-totalCashOutMinor, currency), SplitStatus.Cleared, "Cash locked for trade"),
            new(Guid.CreateVersion7(), openPosId, lot.Id, new Money(principalMinor, currency), SplitStatus.Cleared, $"Open {request.Contracts} {request.OptionTicker}"),
        ];
        if (request.Fee.AmountMinor > 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                feesId,
                lot.Id,
                request.Fee,
                SplitStatus.Cleared,
                "Entry venue fee"));
        }

        Result<LedgerTransaction> txResult = LedgerTransaction.Create(
            strategyId,
            currency,
            LedgerEntryKind.TradeOpen,
            request.Description,
            postedAt,
            splits,
            transactionId: txId);

        if (txResult.IsFailure)
        {
            return Result<(LedgerTransaction, PositionLot)>.Failure(txResult.Error!);
        }

        return Result<(LedgerTransaction, PositionLot)>.Success((txResult.Value, lot));
    }
}
