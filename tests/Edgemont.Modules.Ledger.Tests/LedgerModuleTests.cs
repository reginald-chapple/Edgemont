using System.Net;
using Edgemont.Modules.Ledger.Application;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.Persistence;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Ledger.Tests;

public sealed class LedgerModuleTests
{
    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    [Fact]
    public void LedgerTransactionRejectsUnbalancedSplitsAndCurrencyMismatch()
    {
        StrategyId strategyId = StrategyId.New();
        AccountId a1 = AccountId.New();
        AccountId a2 = AccountId.New();
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        Result<LedgerTransaction> unbalanced = LedgerTransaction.Create(
            strategyId,
            Currency.Usd,
            LedgerEntryKind.Deposit,
            "Unbalanced test",
            now,
            [
                new(Guid.CreateVersion7(), a1, null, Money.UsdCents(1000), SplitStatus.Cleared, "in"),
                new(Guid.CreateVersion7(), a2, null, Money.UsdCents(-999), SplitStatus.Cleared, "out"),
            ]);
        Assert.True(unbalanced.IsFailure);
        Assert.Equal("ledger.unbalanced", unbalanced.Error!.Code);

        Currency eur = Currency.Parse("EUR").Value;
        Result<LedgerTransaction> mixedCurrency = LedgerTransaction.Create(
            strategyId,
            Currency.Usd,
            LedgerEntryKind.Deposit,
            "Mixed currency test",
            now,
            [
                new(Guid.CreateVersion7(), a1, null, Money.UsdCents(500), SplitStatus.Cleared, "usd"),
                new(Guid.CreateVersion7(), a2, null, new Money(-500, eur), SplitStatus.Cleared, "eur"),
            ]);
        Assert.True(mixedCurrency.IsFailure);
        Assert.Equal("ledger.currency_mismatch", mixedCurrency.Error!.Code);
    }

    [Fact]
    public async Task PartialSaleAndIdempotentDeadlineSettlementConserveExactMinorUnits()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        InMemoryArtifactObjectStore store = new();
        using LedgerModuleService svc = new(store, new FixedClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)));
        StrategyId strategyId = StrategyId.New();

        // Provision $100.00 ($25.00 reserve, $75.00 available cash).
        Result<StrategyBalancesDto> provisioned = await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(25)),
            ct);
        Assert.True(provisioned.IsSuccess);
        Assert.Equal(7500L, provisioned.Value.AvailableCash.AmountMinor);
        Assert.Equal(2500L, provisioned.Value.ProtectedReserve.AmountMinor);

        // Open 50 contracts @ 60c ($30.00 principal) + $0.50 fee = $30.50 cash out.
        Result<PositionLotDto> opened = await svc.RecordTradeOpenAsync(
            new RecordTradeOpenRequest(strategyId, MarketEventId.New(), "KXTEST-YES", PositionSide.Yes, 50, Money.UsdCents(60), Money.UsdCents(50), "Buy 50 YES"),
            ct);
        Assert.True(opened.IsSuccess);
        Assert.Equal(50L, opened.Value.ContractsRemaining);
        Assert.Equal(3000L, opened.Value.RemainingCostBasis.AmountMinor);

        // Partial early sale: sell 20 contracts @ 75c ($15.00 gross) - $0.20 fee = $14.80 net cash.
        // Retired basis = 3000 * 20 / 50 = 1200 ($12.00). Gross gain = $3.00.
        Result<PositionLotDto> afterSale = await svc.RecordTradeSaleAsync(
            new RecordTradeSaleRequest(strategyId, opened.Value.LotId, 20, Money.UsdCents(1500), Money.UsdCents(20), "Early partial sale"),
            ct);
        Assert.True(afterSale.IsSuccess);
        Assert.Equal(30L, afterSale.Value.ContractsRemaining);
        Assert.Equal(1800L, afterSale.Value.RemainingCostBasis.AmountMinor);
        Assert.Equal(LotStatus.Open, afterSale.Value.Status);

        // Over-selling remaining 30 contracts must fail.
        Result<PositionLotDto> overSale = await svc.RecordTradeSaleAsync(
            new RecordTradeSaleRequest(strategyId, opened.Value.LotId, 31, Money.UsdCents(2000), Money.UsdCents(0), "Over-sell"),
            ct);
        Assert.True(overSale.IsFailure);

        // Stage deadline settlement for remaining 30 contracts winning at $1.00 ($30.00 gross payout, $0 fee) — twice for idempotency!
        StageSettlementRequest stageReq = new(strategyId, opened.Value.LotId, "settle-2026-12-27", Money.UsdCents(3000), Money.UsdCents(0), "Deadline win");
        Result<PositionLotDto> staged1 = await svc.StageSettlementAsync(stageReq, ct);
        Result<PositionLotDto> staged2 = await svc.StageSettlementAsync(stageReq, ct);
        Assert.True(staged1.IsSuccess);
        Assert.True(staged2.IsSuccess);
        Assert.Equal(staged1.Value.StagedSettlementTransactionId, staged2.Value.StagedSettlementTransactionId);

        // Confirm settlement twice (second call is idempotent no-op).
        Result<PositionLotDto> confirmed1 = await svc.ConfirmSettlementAsync(new ConfirmSettlementRequest(strategyId, opened.Value.LotId), ct);
        Result<PositionLotDto> confirmed2 = await svc.ConfirmSettlementAsync(new ConfirmSettlementRequest(strategyId, opened.Value.LotId), ct);
        Assert.True(confirmed1.IsSuccess);
        Assert.True(confirmed2.IsSuccess);
        Assert.Equal(LotStatus.Closed, confirmed1.Value.Status);
        Assert.Equal(0L, confirmed1.Value.ContractsRemaining);
        Assert.Equal(0L, confirmed1.Value.RemainingCostBasis.AmountMinor);

        // Final balances:
        // Starting Cash = 7500; -3050 (open) + 1480 (partial sale) + 3000 (win settlement) = 8930 ($89.30)
        // Reserve untouched = 2500 ($25.00), Open Positions = 0, Total Equity = 11430 ($114.30)
        // Gross Gains = 300 (sale) + 1200 (settlement) = 1500, Fees = 50 + 20 = 70, Net Realized P&L = +1430 ($14.30).
        Result<StrategyBalancesDto> finalBal = await svc.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(finalBal.IsSuccess);
        Assert.Equal(8930L, finalBal.Value.AvailableCash.AmountMinor);
        Assert.Equal(2500L, finalBal.Value.ProtectedReserve.AmountMinor);
        Assert.Equal(0L, finalBal.Value.LockedInTrades.AmountMinor);
        Assert.Equal(1500L, finalBal.Value.TotalGains.AmountMinor);
        Assert.Equal(0L, finalBal.Value.TotalLosses.AmountMinor);
        Assert.Equal(70L, finalBal.Value.TotalFees.AmountMinor);
        Assert.Equal(1430L, finalBal.Value.NetRealizedPnL.AmountMinor);
        Assert.Equal(11430L, finalBal.Value.TotalEquity.AmountMinor);

        // Export CSV archive into IArtifactObjectStore and verify round-trip.
        Result<string> archiveKey = await svc.ExportStatementArchiveAsync(strategyId, ct);
        Assert.True(archiveKey.IsSuccess);
        Result<byte[]> archivedBytes = await store.GetBytesAsync(archiveKey.Value, ct);
        Assert.True(archivedBytes.IsSuccess);
        string csvText = System.Text.Encoding.UTF8.GetString(archivedBytes.Value);
        Assert.Contains("Date,Description,Account,Money In,Money Out,Status", csvText, StringComparison.Ordinal);
        Assert.DoesNotContain("Debit", csvText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Credit", csvText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParallelTradeOpensSerializeAndNeverBreachProtectedReserve()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using LedgerModuleService svc = new(new InMemoryArtifactObjectStore(), new FixedClock(DateTimeOffset.UtcNow));
        StrategyId strategyId = StrategyId.New();

        // $50.00 total: $30.00 Protected Reserve, $20.00 Available Cash.
        Assert.True((await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(50), Money.UsdDollars(30)),
            ct)).IsSuccess);

        // Fire 10 concurrent trades each costing $10.00 — at most 2 can succeed!
        Task<Result<PositionLotDto>>[] tasks = Enumerable.Range(0, 10)
            .Select(i => svc.RecordTradeOpenAsync(
                new RecordTradeOpenRequest(strategyId, MarketEventId.New(), $"KXCONC-{i}", PositionSide.Yes, 20, Money.UsdCents(50), Money.UsdCents(0), $"Parallel trade {i}"),
                ct))
            .ToArray();

        Result<PositionLotDto>[] results = await Task.WhenAll(tasks);
        int succeeded = results.Count(r => r.IsSuccess);
        Assert.Equal(2, succeeded);

        Result<StrategyBalancesDto> bal = await svc.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(bal.IsSuccess);
        Assert.Equal(0L, bal.Value.AvailableCash.AmountMinor);
        Assert.Equal(3000L, bal.Value.ProtectedReserve.AmountMinor);
        Assert.Equal(2000L, bal.Value.LockedInTrades.AmountMinor);
    }

    [Fact]
    public async Task LedgerMvcPageRendersPlainEnglishRegisterWithoutAccountingJargon()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = new();
        StrategyId strategyId = StrategyId.New();

        ILedgerModule ledger = factory.Services.GetRequiredService<ILedgerModule>();
        Assert.True((await ledger.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(25), Money.UsdDollars(5)),
            ct)).IsSuccess);

        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync($"/strategies/{strategyId}/ledger", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains("$20.00", html, StringComparison.Ordinal);
        Assert.Contains("$5.00", html, StringComparison.Ordinal);
        Assert.Contains("Money In", html, StringComparison.Ordinal);
        Assert.Contains("Money Out", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Debit", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Credit", html, StringComparison.OrdinalIgnoreCase);
    }
}
