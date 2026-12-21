using System.Globalization;

namespace Edgemont.Modules.MarketEvents.Domain;

/// <summary>
/// Pure fixed-precision quote, depth, and effective-resolution timestamp utilities for venue ingestion.
/// Keeps quote prices in exact basis points (<c>0..10000</c>) and liquidity metrics in exact minor units (cents).
/// </summary>
public static class QuoteMath
{
    /// <summary>Maximum valid binary contract price in basis points ($1.0000 = 10,000 bps).</summary>
    public const ushort MaxBps = 10_000;

    /// <summary>
    /// Parses a venue dollar-quote string (e.g., <c>"0.5600"</c> or <c>"0.075"</c>) into exact basis points (<c>0..10000</c>).
    /// Out-of-range or malformed values return <c>0</c>.
    /// </summary>
    public static ushort ParseDollarStringToBps(string? rawDollars)
    {
        if (string.IsNullOrWhiteSpace(rawDollars))
        {
            return 0;
        }

        if (!decimal.TryParse(rawDollars.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal dollars))
        {
            return 0;
        }

        return DollarsToBps(dollars);
    }

    /// <summary>
    /// Converts a decimal dollar price in <c>[0, 1]</c> to basis points (<c>0..10000</c>) using midpoint-away-from-zero rounding.
    /// </summary>
    public static ushort DollarsToBps(decimal dollars)
    {
        if (dollars <= 0m)
        {
            return 0;
        }

        if (dollars >= 1m)
        {
            return MaxBps;
        }

        decimal scaled = Math.Round(dollars * 10_000m, 0, MidpointRounding.AwayFromZero);
        return (ushort)Math.Clamp((int)scaled, 0, MaxBps);
    }

    /// <summary>
    /// Converts an integer cent price (<c>0..100</c>) into basis points (<c>0..10000</c>).
    /// </summary>
    public static ushort CentsToBps(int cents) =>
        (ushort)(Math.Clamp(cents, 0, 100) * 100);

    /// <summary>
    /// Parses a venue fixed-point contract quantity string (e.g., <c>"10.00"</c>) into a non-negative <see cref="decimal"/>.
    /// </summary>
    public static decimal ParseNonNegativeDecimal(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return 0m;
        }

        if (!decimal.TryParse(rawValue.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed))
        {
            return 0m;
        }

        return parsed > 0m ? parsed : 0m;
    }

    /// <summary>
    /// Computes exact executable notional dollar depth in cents from a basis-point price and contract size:
    /// <c>floor(priceBps * contracts / 100)</c>, clamped to non-negative <see cref="long"/>.
    /// </summary>
    public static long ComputeNotionalCents(ushort priceBps, decimal contracts)
    {
        if (priceBps == 0 || contracts <= 0m)
        {
            return 0L;
        }

        decimal cents = Math.Floor((priceBps * contracts) / 100m);
        if (cents <= 0m)
        {
            return 0L;
        }

        return cents >= long.MaxValue ? long.MaxValue : (long)cents;
    }

    /// <summary>
    /// Converts a USD dollar amount (e.g., Polymarket <c>volume24hr</c> or <c>liquidityNum</c>) into exact non-negative cents.
    /// </summary>
    public static long DollarsToCents(decimal dollars)
    {
        if (dollars <= 0m)
        {
            return 0L;
        }

        decimal cents = Math.Round(dollars * 100m, 0, MidpointRounding.AwayFromZero);
        return cents >= long.MaxValue ? long.MaxValue : (long)cents;
    }

    /// <summary>
    /// Selects the effective resolution timestamp for a contract or event, preferring
    /// <paramref name="expectedExpirationTime"/> and <paramref name="strikeDate"/> over
    /// settlement-dispute-buffered <paramref name="closeTime"/>.
    /// </summary>
    public static DateTimeOffset? ResolveEffectiveExpiration(
        DateTimeOffset? expectedExpirationTime,
        DateTimeOffset? strikeDate,
        DateTimeOffset? closeTime)
    {
        if (expectedExpirationTime.HasValue)
        {
            return expectedExpirationTime.Value;
        }

        if (strikeDate.HasValue)
        {
            return strikeDate.Value;
        }

        return closeTime;
    }

    /// <summary>
    /// Parses an ISO-8601 UTC timestamp string safely.
    /// </summary>
    public static DateTimeOffset? ParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset dto)
            ? dto
            : null;
    }
}
