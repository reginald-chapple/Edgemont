using System.Globalization;

namespace Edgemont.SharedKernel;

/// <summary>
/// ISO-4217 three-letter currency code (e.g., <c>USD</c>) stored as an uppercase ASCII value object.
/// </summary>
public readonly record struct Currency
{
    /// <summary>
    /// Canonical United States Dollar currency (<c>USD</c>).
    /// </summary>
    public static readonly Currency Usd = new("USD");

    private Currency(string code)
    {
        Code = code;
    }

    /// <summary>
    /// Gets the normalized uppercase 3-letter ISO-4217 currency code.
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// Parses and validates an ISO-4217 3-letter ASCII alphabetic currency code.
    /// </summary>
    /// <param name="raw">Raw currency string.</param>
    /// <returns>A validated <see cref="Currency"/> or a domain error.</returns>
    public static Result<Currency> Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Result<Currency>.Failure(
                DomainError.Validation("currency.empty", "Please specify a valid three-letter currency code."));
        }

        string trimmed = raw.Trim().ToUpperInvariant();
        if (trimmed.Length != 3 || !char.IsAsciiLetter(trimmed[0]) || !char.IsAsciiLetter(trimmed[1]) || !char.IsAsciiLetter(trimmed[2]))
        {
            return Result<Currency>.Failure(
                DomainError.Validation("currency.invalid", "Currency code must be exactly three letters (for example, USD)."));
        }

        return Result<Currency>.Success(new Currency(trimmed));
    }

    /// <inheritdoc />
    public override string ToString() => Code;
}

/// <summary>
/// Exact 64-bit integer minor-unit monetary value (e.g., cents for USD) paired with an ISO-4217 <see cref="Currency"/>.
/// Persisted as PostgreSQL <c>BIGINT</c>; conversion to IEEE 754 <see cref="double"/> is strictly confined to math solver bridges.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    /// <summary>
    /// Initializes a <see cref="Money"/> value from exact minor units and currency.
    /// </summary>
    /// <param name="amountMinor">Exact signed minor units (e.g., <c>1250</c> = <c>$12.50</c>).</param>
    /// <param name="currency">ISO-4217 currency.</param>
    public Money(long amountMinor, Currency currency)
    {
        AmountMinor = amountMinor;
        Currency = currency;
    }

    /// <summary>
    /// Gets the exact signed minor-unit amount (cents for USD).
    /// </summary>
    public long AmountMinor { get; }

    /// <summary>
    /// Gets the ISO-4217 currency.
    /// </summary>
    public Currency Currency { get; }

    /// <summary>
    /// Creates a zero-value <see cref="Money"/> instance in the specified currency.
    /// </summary>
    /// <param name="currency">ISO-4217 currency.</param>
    /// <returns>Zero <see cref="Money"/>.</returns>
    public static Money Zero(Currency currency) => new(0L, currency);

    /// <summary>
    /// Creates a USD <see cref="Money"/> instance from exact minor units (cents).
    /// </summary>
    /// <param name="cents">Signed cents.</param>
    /// <returns>USD <see cref="Money"/>.</returns>
    public static Money UsdCents(long cents) => new(cents, Currency.Usd);

    /// <summary>
    /// Creates a USD <see cref="Money"/> instance from whole dollars using checked integer arithmetic.
    /// </summary>
    /// <param name="wholeDollars">Signed whole dollars.</param>
    /// <returns>USD <see cref="Money"/>.</returns>
    public static Money UsdDollars(long wholeDollars) => new(checked(wholeDollars * 100L), Currency.Usd);

    /// <summary>
    /// Returns the greater of this amount and zero (preserving currency).
    /// </summary>
    /// <returns>Non-negative <see cref="Money"/>.</returns>
    public Money MaxZero() => AmountMinor > 0L ? this : new Money(0L, Currency);

    /// <summary>
    /// Converts exact minor units to major-unit <see cref="double"/> solely for mathematical solver bridges.
    /// </summary>
    /// <returns>Approximate major-unit floating-point value.</returns>
    public double ToMajorDouble() => AmountMinor / 100.0;

    /// <summary>
    /// Adds two <see cref="Money"/> values of matching currency using checked 64-bit integer arithmetic.
    /// </summary>
    /// <param name="other">Addend.</param>
    /// <returns>Sum or a domain error on currency mismatch or overflow.</returns>
    public Result<Money> CheckedAdd(Money other)
    {
        if (Currency != other.Currency)
        {
            return Result<Money>.Failure(
                DomainError.Validation("money.currency_mismatch", "Amounts must use the same currency."));
        }

        try
        {
            return Result<Money>.Success(new Money(checked(AmountMinor + other.AmountMinor), Currency));
        }
        catch (OverflowException)
        {
            return Result<Money>.Failure(
                DomainError.Validation("money.overflow", "The resulting amount is too large to represent safely."));
        }
    }

    /// <summary>
    /// Subtracts <paramref name="other"/> from this value using checked 64-bit integer arithmetic.
    /// </summary>
    /// <param name="other">Subtrahend.</param>
    /// <returns>Difference or a domain error on currency mismatch or overflow.</returns>
    public Result<Money> CheckedSubtract(Money other)
    {
        if (Currency != other.Currency)
        {
            return Result<Money>.Failure(
                DomainError.Validation("money.currency_mismatch", "Amounts must use the same currency."));
        }

        try
        {
            return Result<Money>.Success(new Money(checked(AmountMinor - other.AmountMinor), Currency));
        }
        catch (OverflowException)
        {
            return Result<Money>.Failure(
                DomainError.Validation("money.overflow", "The resulting amount is outside the supported range."));
        }
    }

    /// <summary>
    /// Formats the amount in plain English (e.g., <c>$12.50</c> or <c>-$4.00</c> for USD).
    /// </summary>
    /// <returns>Formatted currency string.</returns>
    public string FormatPlain()
    {
        bool negative = AmountMinor < 0;
        ulong absMinor = negative ? unchecked((ulong)(-AmountMinor)) : (ulong)AmountMinor;
        ulong major = absMinor / 100UL;
        ulong minor = absMinor % 100UL;
        string sign = negative ? "-" : string.Empty;

        return Currency == Currency.Usd
            ? string.Create(CultureInfo.InvariantCulture, $"{sign}${major:N0}.{minor:D2}")
            : string.Create(CultureInfo.InvariantCulture, $"{sign}{major:N0}.{minor:D2} {Currency.Code}");
    }

    /// <inheritdoc />
    public int CompareTo(Money other)
    {
        if (Currency != other.Currency)
        {
            throw new InvalidOperationException($"Cannot compare Money in {Currency.Code} with {other.Currency.Code}.");
        }

        return AmountMinor.CompareTo(other.AmountMinor);
    }

    /// <summary>Determines whether <paramref name="left"/> is strictly less than <paramref name="right"/>.</summary>
    public static bool operator <(Money left, Money right) => left.CompareTo(right) < 0;

    /// <summary>Determines whether <paramref name="left"/> is less than or equal to <paramref name="right"/>.</summary>
    public static bool operator <=(Money left, Money right) => left.CompareTo(right) <= 0;

    /// <summary>Determines whether <paramref name="left"/> is strictly greater than <paramref name="right"/>.</summary>
    public static bool operator >(Money left, Money right) => left.CompareTo(right) > 0;

    /// <summary>Determines whether <paramref name="left"/> is greater than or equal to <paramref name="right"/>.</summary>
    public static bool operator >=(Money left, Money right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public override string ToString() => FormatPlain();
}
