namespace Edgemont.SharedKernel;

/// <summary>Strongly typed UUIDv7 identifier for a Strategy aggregate.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct StrategyId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="StrategyId"/>.</summary>
    public static StrategyId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for a Market Event aggregate.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct MarketEventId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="MarketEventId"/>.</summary>
    public static MarketEventId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for a Macro Strategy Goal Plan.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct PlanId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="PlanId"/>.</summary>
    public static PlanId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for an individual picked event inside a Plan.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct PlanPickId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="PlanPickId"/>.</summary>
    public static PlanPickId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for a saved Playbook forecast.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct ForecastId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="ForecastId"/>.</summary>
    public static ForecastId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for a Ledger account.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct AccountId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="AccountId"/>.</summary>
    public static AccountId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for a zero-sum Ledger transaction.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct TransactionId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="TransactionId"/>.</summary>
    public static TransactionId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>Strongly typed UUIDv7 identifier for a cost-basis Position Lot.</summary>
/// <param name="Value">Underlying UUIDv7 value.</param>
public readonly record struct LotId(Guid Value)
{
    /// <summary>Generates a new time-ordered UUIDv7 <see cref="LotId"/>.</summary>
    public static LotId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
