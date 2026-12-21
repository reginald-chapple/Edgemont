using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Domain;

/// <summary>
/// Cost-basis tracking aggregate for an open prediction-market contract position.
/// Retires exact proportional minor-unit cost basis on partial early sales and releases
/// the exact remaining balance on full exit or deadline settlement with zero penny drift.
/// </summary>
public sealed class PositionLot : AggregateRoot<LotId>
{
    private PositionLot(
        LotId id,
        StrategyId strategyId,
        AccountId openPositionsAccountId,
        Currency currency,
        MarketEventId marketEventId,
        string optionTicker,
        PositionSide side,
        long contractsOpened,
        long contractsRemaining,
        Money unitCost,
        Money openingCostBasis,
        Money remainingCostBasis,
        LotStatus status,
        TransactionId openedTransactionId,
        TransactionId? stagedSettlementTransactionId,
        string? settlementKey,
        TransactionId? closedTransactionId)
        : base(id)
    {
        StrategyId = strategyId;
        OpenPositionsAccountId = openPositionsAccountId;
        Currency = currency;
        MarketEventId = marketEventId;
        OptionTicker = optionTicker;
        Side = side;
        ContractsOpened = contractsOpened;
        ContractsRemaining = contractsRemaining;
        UnitCost = unitCost;
        OpeningCostBasis = openingCostBasis;
        RemainingCostBasis = remainingCostBasis;
        Status = status;
        OpenedTransactionId = openedTransactionId;
        StagedSettlementTransactionId = stagedSettlementTransactionId;
        SettlementKey = settlementKey;
        ClosedTransactionId = closedTransactionId;
    }

    /// <summary>Owning Strategy identifier.</summary>
    public StrategyId StrategyId { get; }

    /// <summary>Open Positions asset account holding this lot's cost basis.</summary>
    public AccountId OpenPositionsAccountId { get; }

    /// <summary>Book currency.</summary>
    public Currency Currency { get; }

    /// <summary>Linked Market Event identifier.</summary>
    public MarketEventId MarketEventId { get; }

    /// <summary>Venue contract/option ticker.</summary>
    public string OptionTicker { get; }

    /// <summary>Contract side (YES or NO).</summary>
    public PositionSide Side { get; }

    /// <summary>Original whole contracts purchased.</summary>
    public long ContractsOpened { get; }

    /// <summary>Remaining open whole contracts.</summary>
    public long ContractsRemaining { get; private set; }

    /// <summary>Entry unit cost per contract.</summary>
    public Money UnitCost { get; }

    /// <summary>Initial total cost basis (<c>ContractsOpened * UnitCost</c>).</summary>
    public Money OpeningCostBasis { get; }

    /// <summary>Remaining unretired cost basis.</summary>
    public Money RemainingCostBasis { get; private set; }

    /// <summary>Current lot lifecycle status.</summary>
    public LotStatus Status { get; private set; }

    /// <summary>Journal transaction that opened this lot.</summary>
    public TransactionId OpenedTransactionId { get; }

    /// <summary>Optional pending deadline settlement transaction.</summary>
    public TransactionId? StagedSettlementTransactionId { get; private set; }

    /// <summary>Idempotency key for deadline settlement.</summary>
    public string? SettlementKey { get; private set; }

    /// <summary>Final closing transaction when <see cref="Status"/> is <see cref="LotStatus.Closed"/>.</summary>
    public TransactionId? ClosedTransactionId { get; private set; }

    /// <summary>Opens a new validated <see cref="PositionLot"/>.</summary>
    public static Result<PositionLot> Open(
        StrategyId strategyId,
        AccountId openPositionsAccountId,
        Currency currency,
        MarketEventId marketEventId,
        string optionTicker,
        PositionSide side,
        long contracts,
        Money unitCost,
        TransactionId openedTransactionId,
        LotId? lotId = null)
    {
        string cleanTicker = (optionTicker ?? string.Empty).Trim();
        if (cleanTicker.Length is < 1 or > 96)
        {
            return Result<PositionLot>.Failure(
                DomainError.Validation("lot.invalid_ticker", "Option ticker must be between 1 and 96 characters."));
        }

        if (contracts <= 0)
        {
            return Result<PositionLot>.Failure(
                DomainError.Validation("lot.invalid_contracts", "Contract count must be at least 1."));
        }

        if (unitCost.Currency != currency || unitCost.AmountMinor <= 0)
        {
            return Result<PositionLot>.Failure(
                DomainError.Validation("lot.invalid_unit_cost", "Contract price must be positive and match the strategy currency."));
        }

        long basisMinor;
        try
        {
            basisMinor = checked(contracts * unitCost.AmountMinor);
        }
        catch (OverflowException)
        {
            return Result<PositionLot>.Failure(
                DomainError.Validation("lot.cost_overflow", "Total trade cost exceeds the supported range."));
        }

        Money basis = new(basisMinor, currency);
        return Result<PositionLot>.Success(new PositionLot(
            lotId ?? LotId.New(),
            strategyId,
            openPositionsAccountId,
            currency,
            marketEventId,
            cleanTicker,
            side,
            contracts,
            contracts,
            unitCost,
            basis,
            basis,
            LotStatus.Open,
            openedTransactionId,
            null,
            null,
            null));
    }

    /// <summary>
    /// Computes the exact minor-unit cost basis to retire when selling <paramref name="contractsSold"/> contracts
    /// without mutating the lot. Retires the exact remainder on a full close.
    /// </summary>
    public Result<Money> CalculateProportionalRetirementBasis(long contractsSold)
    {
        if (Status != LotStatus.Open)
        {
            return Result<Money>.Failure(
                DomainError.Conflict("lot.not_open", "This position is no longer open for early sales."));
        }

        if (contractsSold <= 0 || contractsSold > ContractsRemaining)
        {
            return Result<Money>.Failure(
                DomainError.Validation("lot.invalid_sale_qty", "Contracts sold must be between 1 and the remaining open contracts."));
        }

        if (contractsSold == ContractsRemaining)
        {
            return Result<Money>.Success(RemainingCostBasis);
        }

        // Deterministic integer division ensuring at least 1 minor unit remains per remaining contract.
        long retiredMinor = (long)((Int128)RemainingCostBasis.AmountMinor * contractsSold / ContractsRemaining);
        long remainingAfter = RemainingCostBasis.AmountMinor - retiredMinor;
        long contractsAfter = ContractsRemaining - contractsSold;
        if (remainingAfter < contractsAfter)
        {
            retiredMinor = RemainingCostBasis.AmountMinor - contractsAfter;
        }

        return Result<Money>.Success(new Money(retiredMinor, Currency));
    }

    /// <summary>Applies a confirmed early sale reducing remaining contracts and cost basis.</summary>
    public Result ApplySale(long contractsSold, Money retiredBasis, TransactionId saleTransactionId)
    {
        if (Status != LotStatus.Open)
        {
            return Result.Failure(DomainError.Conflict("lot.not_open", "Position is not open."));
        }

        if (contractsSold <= 0 || contractsSold > ContractsRemaining)
        {
            return Result.Failure(DomainError.Validation("lot.invalid_sale_qty", "Invalid contract sale quantity."));
        }

        if (retiredBasis.Currency != Currency || retiredBasis.AmountMinor <= 0 || retiredBasis.AmountMinor > RemainingCostBasis.AmountMinor)
        {
            return Result.Failure(DomainError.Validation("lot.invalid_basis", "Invalid retired cost basis."));
        }

        ContractsRemaining -= contractsSold;
        RemainingCostBasis = new Money(RemainingCostBasis.AmountMinor - retiredBasis.AmountMinor, Currency);

        if (ContractsRemaining == 0)
        {
            Status = LotStatus.Closed;
            ClosedTransactionId = saleTransactionId;
        }

        return Result.Success();
    }

    /// <summary>Stages a pending deadline settlement transaction on an open lot.</summary>
    public Result StageSettlement(string settlementKey, TransactionId stagedTxId)
    {
        if (Status == LotStatus.SettlementStaged && string.Equals(SettlementKey, settlementKey, StringComparison.Ordinal))
        {
            return Result.Success();
        }

        if (Status != LotStatus.Open)
        {
            return Result.Failure(DomainError.Conflict("lot.cannot_stage", "Settlement cannot be staged for this position."));
        }

        string cleanKey = (settlementKey ?? string.Empty).Trim();
        if (cleanKey.Length is < 1 or > 120)
        {
            return Result.Failure(DomainError.Validation("lot.invalid_settlement_key", "Settlement reference key is required."));
        }

        Status = LotStatus.SettlementStaged;
        SettlementKey = cleanKey;
        StagedSettlementTransactionId = stagedTxId;
        return Result.Success();
    }

    /// <summary>Confirms a staged deadline settlement, zeroing remaining contracts and cost basis.</summary>
    public Result ConfirmSettlement(TransactionId confirmedTxId)
    {
        if (Status != LotStatus.SettlementStaged || StagedSettlementTransactionId != confirmedTxId)
        {
            return Result.Failure(DomainError.Conflict("lot.not_staged", "No matching staged settlement exists for this position."));
        }

        ContractsRemaining = 0;
        RemainingCostBasis = Money.Zero(Currency);
        Status = LotStatus.Closed;
        StagedSettlementTransactionId = null;
        ClosedTransactionId = confirmedTxId;
        return Result.Success();
    }

    /// <summary>Rehydrates a persisted <see cref="PositionLot"/> row from PostgreSQL.</summary>
    public static PositionLot Rehydrate(
        LotId id,
        StrategyId strategyId,
        AccountId openPositionsAccountId,
        Currency currency,
        MarketEventId marketEventId,
        string optionTicker,
        PositionSide side,
        long contractsOpened,
        long contractsRemaining,
        Money unitCost,
        Money openingCostBasis,
        Money remainingCostBasis,
        LotStatus status,
        TransactionId openedTransactionId,
        TransactionId? stagedSettlementTransactionId,
        string? settlementKey,
        TransactionId? closedTransactionId) =>
        new(
            id,
            strategyId,
            openPositionsAccountId,
            currency,
            marketEventId,
            optionTicker,
            side,
            contractsOpened,
            contractsRemaining,
            unitCost,
            openingCostBasis,
            remainingCostBasis,
            status,
            openedTransactionId,
            stagedSettlementTransactionId,
            settlementKey,
            closedTransactionId);

    /// <summary>Converts this aggregate into a read-only cross-module DTO.</summary>
    public PositionLotDto ToDto() => new(
        Id,
        StrategyId,
        MarketEventId,
        OptionTicker,
        Side,
        ContractsOpened,
        ContractsRemaining,
        UnitCost,
        RemainingCostBasis,
        Status,
        OpenedTransactionId,
        StagedSettlementTransactionId,
        ClosedTransactionId);
}
