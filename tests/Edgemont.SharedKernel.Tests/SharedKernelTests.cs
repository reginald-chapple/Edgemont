using Edgemont.Persistence;
using Edgemont.SharedKernel;
using Xunit;

namespace Edgemont.SharedKernel.Tests;

public sealed class SharedKernelTests
{
    [Fact]
    public void MoneyCheckedArithmeticConservesExactMinorUnitsAndRejectsMismatch()
    {
        Money a = Money.UsdCents(1250);
        Money b = Money.UsdCents(750);

        Result<Money> sum = a.CheckedAdd(b);
        Assert.True(sum.IsSuccess);
        Assert.Equal(2000L, sum.Value.AmountMinor);
        Assert.Equal("$20.00", sum.Value.FormatPlain());

        Result<Currency> eur = Currency.Parse("eur");
        Assert.True(eur.IsSuccess);
        Assert.Equal("EUR", eur.Value.Code);

        Result<Money> mismatch = a.CheckedAdd(new Money(100, eur.Value));
        Assert.True(mismatch.IsFailure);
        Assert.Equal("money.currency_mismatch", mismatch.Error!.Code);
    }

    [Fact]
    public void MoneyCheckedAddRejectsInt64Overflow()
    {
        Money max = Money.UsdCents(long.MaxValue);
        Result<Money> overflow = max.CheckedAdd(Money.UsdCents(1));
        Assert.True(overflow.IsFailure);
        Assert.Equal("money.overflow", overflow.Error!.Code);
    }

    [Fact]
    public void DomainCategoryRoundTripsAllSixSlugs()
    {
        Assert.Equal(6, DomainCategoryExtensions.All.Count);
        foreach (DomainCategory cat in DomainCategoryExtensions.All)
        {
            Result<DomainCategory> parsed = DomainCategoryExtensions.ParseSlug(cat.ToSlug());
            Assert.True(parsed.IsSuccess);
            Assert.Equal(cat, parsed.Value);
            Assert.False(string.IsNullOrWhiteSpace(cat.ToDisplayLabel()));
        }
    }

    [Fact]
    public void SqlMigrationRunnerDiscoversAllNinePg19MigrationsInOrder()
    {
        IReadOnlyList<string> migrations = SqlMigrationRunner.DiscoverMigrations();
        Assert.Equal(9, migrations.Count);
        Assert.Contains("0001_shared_extensions_and_types.sql", migrations[0], StringComparison.Ordinal);
        Assert.Contains("0009_market_liquidity_and_filter_telemetry.sql", migrations[8], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../escape.json")]
    [InlineData("/leading/slash.json")]
    [InlineData("a\\b.json")]
    [InlineData("a//b.json")]
    [InlineData("")]
    public async Task ArtifactStoreRejectsUnsafeKeys(string badKey)
    {
        InMemoryArtifactObjectStore store = new();
        Result put = await store.PutBytesAsync(badKey, "application/json", new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);
        Assert.True(put.IsFailure);
    }
}
