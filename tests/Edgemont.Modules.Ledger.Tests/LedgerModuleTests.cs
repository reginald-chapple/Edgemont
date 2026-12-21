using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Edgemont.Modules.Ledger.Application;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.Modules.Ledger.Persistence;
using Edgemont.Persistence;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Ledger.Tests;

public sealed partial class LedgerModuleTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "Debit",
        "Credit",
        "PostgreSQL",
        "Npgsql",
        "RustFS",
        "SearXNG",
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
    ];

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AntiforgeryTokenRegex();

    private static string ExtractAntiforgeryToken(string html)
    {
        Match match = AntiforgeryTokenRegex().Match(html);
        Assert.True(match.Success, "Expected antiforgery hidden input in rendered HTML.");
        return match.Groups[1].Value;
    }

    [Fact]
    public void LedgerTransactionEnforcesZeroSumAndAllStructuralInvariants()
    {
        StrategyId strategyId = StrategyId.New();
        AccountId a1 = AccountId.New();
        AccountId a2 = AccountId.New();
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        // Unbalanced splits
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

        // Currency mismatch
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

        // Mixed pending & cleared split status
        Result<LedgerTransaction> mixedStatus = LedgerTransaction.Create(
            strategyId,
            Currency.Usd,
            LedgerEntryKind.Settlement,
            "Mixed status test",
            now,
            [
                new(Guid.CreateVersion7(), a1, null, Money.UsdCents(500), SplitStatus.Pending, "p"),
                new(Guid.CreateVersion7(), a2, null, Money.UsdCents(-500), SplitStatus.Cleared, "c"),
            ]);
        Assert.True(mixedStatus.IsFailure);
        Assert.Equal("ledger.mixed_split_status", mixedStatus.Error!.Code);

        // Reversal entry missing reversesTransactionId
        Result<LedgerTransaction> missingReversalLink = LedgerTransaction.Create(
            strategyId,
            Currency.Usd,
            LedgerEntryKind.Reversal,
            "Reversal without target",
            now,
            [
                new(Guid.CreateVersion7(), a1, null, Money.UsdCents(100), SplitStatus.Cleared, "a"),
                new(Guid.CreateVersion7(), a2, null, Money.UsdCents(-100), SplitStatus.Cleared, "b"),
            ]);
        Assert.True(missingReversalLink.IsFailure);
        Assert.Equal("ledger.invalid_reversal_link", missingReversalLink.Error!.Code);

        // Self-reversal rejected
        TransactionId selfId = TransactionId.New();
        Result<LedgerTransaction> selfReversal = LedgerTransaction.Create(
            strategyId,
            Currency.Usd,
            LedgerEntryKind.Reversal,
            "Self reversal",
            now,
            [
                new(Guid.CreateVersion7(), a1, null, Money.UsdCents(100), SplitStatus.Cleared, "a"),
                new(Guid.CreateVersion7(), a2, null, Money.UsdCents(-100), SplitStatus.Cleared, "b"),
            ],
            reversesTransactionId: selfId,
            transactionId: selfId);
        Assert.True(selfReversal.IsFailure);
        Assert.Equal("ledger.self_reversal", selfReversal.Error!.Code);

        // Reconciled status without timestamp rejected
        Result<LedgerTransaction> missingReconciledTs = LedgerTransaction.Create(
            strategyId,
            Currency.Usd,
            LedgerEntryKind.Deposit,
            "Missing reconciled timestamp",
            now,
            [
                new(Guid.CreateVersion7(), a1, null, Money.UsdCents(100), SplitStatus.Reconciled, "a"),
                new(Guid.CreateVersion7(), a2, null, Money.UsdCents(-100), SplitStatus.Reconciled, "b"),
            ]);
        Assert.True(missingReconciledTs.IsFailure);
        Assert.Equal("ledger.invalid_reconciled_at", missingReconciledTs.Error!.Code);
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
        string csvText = Encoding.UTF8.GetString(archivedBytes.Value);
        Assert.Contains("Date,Description,Account,Money In,Money Out,Status", csvText, StringComparison.Ordinal);
        Assert.DoesNotContain("Debit", csvText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Credit", csvText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SubAccountCreationRejectsDuplicatesAndPreservesHierarchy()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using LedgerModuleService svc = new(new InMemoryArtifactObjectStore(), new FixedClock(DateTimeOffset.UtcNow));
        StrategyId strategyId = StrategyId.New();

        Assert.True((await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20)),
            ct)).IsSuccess);

        Result<IReadOnlyList<AccountTreeNodeDto>> tree = await svc.GetAccountTreeAsync(strategyId, ct);
        Assert.True(tree.IsSuccess);
        AccountTreeNodeDto cashRoot = Assert.Single(tree.Value, a => a.SystemRole == SystemAccountRole.AvailableCash);
        Assert.Equal(8000L, cashRoot.RolledUpBalance.AmountMinor);

        Result<AccountTreeNodeDto> child = await svc.CreateSubAccountAsync(
            new CreateSubAccountRequest(strategyId, cashRoot.AccountId, "1010", "Kalshi Cash", "Venue cash bucket"),
            ct);
        Assert.True(child.IsSuccess);
        Assert.Equal(cashRoot.AccountId, child.Value.ParentId);
        Assert.Equal(AccountKind.Asset, child.Value.Kind);
        Assert.Null(child.Value.SystemRole);

        // Duplicate code rejected
        Result<AccountTreeNodeDto> dupCode = await svc.CreateSubAccountAsync(
            new CreateSubAccountRequest(strategyId, cashRoot.AccountId, "1010", "Other Bucket"),
            ct);
        Assert.True(dupCode.IsFailure);
        Assert.Equal("ledger.duplicate_code", dupCode.Error!.Code);

        // Duplicate sibling name rejected
        Result<AccountTreeNodeDto> dupName = await svc.CreateSubAccountAsync(
            new CreateSubAccountRequest(strategyId, cashRoot.AccountId, "1020", "kalshi cash"),
            ct);
        Assert.True(dupName.IsFailure);
        Assert.Equal("ledger.duplicate_name", dupName.Error!.Code);
    }

    [Fact]
    public async Task SaleWhoseFeeExceedsProceedsCannotBreachProtectedReserve()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using LedgerModuleService svc = new(new InMemoryArtifactObjectStore(), new FixedClock(DateTimeOffset.UtcNow));
        StrategyId strategyId = StrategyId.New();

        // $50.00 total: $30.00 Protected Reserve, $20.00 Available Cash.
        Assert.True((await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(50), Money.UsdDollars(30)),
            ct)).IsSuccess);

        // Spend all $20.00 of Available Cash on 20 contracts @ $1.00.
        Result<PositionLotDto> opened = await svc.RecordTradeOpenAsync(
            new RecordTradeOpenRequest(strategyId, MarketEventId.New(), "KXEDGE-YES", PositionSide.Yes, 20, Money.UsdCents(100), Money.UsdCents(0), "Full cash entry"),
            ct);
        Assert.True(opened.IsSuccess);

        // Attempting a sale where fee ($0.50) > gross proceeds ($0.10) needs $0.40 of Available Cash — must fail!
        Result<PositionLotDto> feeOverdraft = await svc.RecordTradeSaleAsync(
            new RecordTradeSaleRequest(strategyId, opened.Value.LotId, 10, Money.UsdCents(10), Money.UsdCents(50), "Fee exceeds proceeds"),
            ct);
        Assert.True(feeOverdraft.IsFailure);
        Assert.Equal("ledger.insufficient_cash", feeOverdraft.Error!.Code);
    }

    [Fact]
    public async Task CsvExportNeutralizesSpreadsheetFormulaInjection()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        InMemoryArtifactObjectStore store = new();
        using LedgerModuleService svc = new(store, new FixedClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)));
        StrategyId strategyId = StrategyId.New();

        Assert.True((await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20), "=HYPERLINK(\"http://evil\")"),
            ct)).IsSuccess);

        Result<string> key = await svc.ExportStatementArchiveAsync(strategyId, ct);
        Assert.True(key.IsSuccess);
        Result<byte[]> bytes = await store.GetBytesAsync(key.Value, ct);
        Assert.True(bytes.IsSuccess);
        string csv = Encoding.UTF8.GetString(bytes.Value);
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\")\"", csv, StringComparison.Ordinal);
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
        Assert.Equal(2, results.Count(r => r.IsSuccess));

        Result<StrategyBalancesDto> bal = await svc.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(bal.IsSuccess);
        Assert.Equal(0L, bal.Value.AvailableCash.AmountMinor);
        Assert.Equal(3000L, bal.Value.ProtectedReserve.AmountMinor);
        Assert.Equal(2000L, bal.Value.LockedInTrades.AmountMinor);
    }

    [Fact]
    public async Task ParallelPartialSalesNeverOversellLotContracts()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using LedgerModuleService svc = new(new InMemoryArtifactObjectStore(), new FixedClock(DateTimeOffset.UtcNow));
        StrategyId strategyId = StrategyId.New();

        Assert.True((await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20)),
            ct)).IsSuccess);

        // Open 50 contracts @ 60c ($30.00 cost basis).
        Result<PositionLotDto> opened = await svc.RecordTradeOpenAsync(
            new RecordTradeOpenRequest(strategyId, MarketEventId.New(), "KXRACE-YES", PositionSide.Yes, 50, Money.UsdCents(60), Money.UsdCents(0), "Race lot"),
            ct);
        Assert.True(opened.IsSuccess);

        // Fire 10 concurrent sales of 15 contracts each -> at most 3 can succeed (45 sold, 5 remaining).
        Task<Result<PositionLotDto>>[] sales = Enumerable.Range(0, 10)
            .Select(i => svc.RecordTradeSaleAsync(
                new RecordTradeSaleRequest(strategyId, opened.Value.LotId, 15, Money.UsdCents(1050), Money.UsdCents(0), $"Parallel sale {i}"),
                ct))
            .ToArray();

        Result<PositionLotDto>[] results = await Task.WhenAll(sales);
        Assert.Equal(3, results.Count(r => r.IsSuccess));

        Result<IReadOnlyList<PositionLotDto>> lots = await svc.GetPositionLotsAsync(strategyId, ct);
        Assert.True(lots.IsSuccess);
        PositionLotDto lot = Assert.Single(lots.Value);
        Assert.Equal(5L, lot.ContractsRemaining);
        Assert.Equal(300L, lot.RemainingCostBasis.AmountMinor);
        Assert.Equal(LotStatus.Open, lot.Status);
    }

    [Fact]
    public async Task ParallelWithdrawalsNeverBreachProtectedReserve()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using LedgerModuleService svc = new(new InMemoryArtifactObjectStore(), new FixedClock(DateTimeOffset.UtcNow));
        StrategyId strategyId = StrategyId.New();

        // $50.00 total: $30.00 reserve, $20.00 available cash.
        Assert.True((await svc.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(50), Money.UsdDollars(30)),
            ct)).IsSuccess);

        // Fire 10 concurrent $10.00 withdrawals -> at most 2 can succeed.
        Task<Result<TransactionId>>[] withdrawals = Enumerable.Range(0, 10)
            .Select(i => svc.RecordCapitalTransferAsync(
                new CapitalTransferRequest(strategyId, CapitalTransferKind.WithdrawFromAvailableCash, Money.UsdDollars(10), $"Withdraw {i}"),
                ct))
            .ToArray();

        Result<TransactionId>[] results = await Task.WhenAll(withdrawals);
        Assert.Equal(2, results.Count(r => r.IsSuccess));

        Result<StrategyBalancesDto> bal = await svc.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(bal.IsSuccess);
        Assert.Equal(0L, bal.Value.AvailableCash.AmountMinor);
        Assert.Equal(3000L, bal.Value.ProtectedReserve.AmountMinor);
    }

    [Fact]
    public void PostgresLedgerRepositoryEnforcesCanonicalLockOrderingAndRecursiveRollupSql()
    {
        Assert.Contains("ORDER BY id ASC", PostgresLedgerRepository.LockAccountsSql, StringComparison.Ordinal);
        Assert.Contains("FOR NO KEY UPDATE", PostgresLedgerRepository.LockAccountsSql, StringComparison.Ordinal);
        Assert.Contains("FOR NO KEY UPDATE", PostgresLedgerRepository.LockLotSql, StringComparison.Ordinal);
        Assert.Contains("WITH RECURSIVE", PostgresLedgerRepository.AccountTreeRollupSql, StringComparison.Ordinal);
        Assert.Contains("status IN ('cleared', 'reconciled')", PostgresLedgerRepository.AccountTreeRollupSql, StringComparison.Ordinal);

        // Verify all enum SQL mappings round-trip cleanly without exceptions.
        foreach (AccountKind kind in Enum.GetValues<AccountKind>())
        {
            Assert.Equal(kind, PostgresLedgerRepository.ParseAccountKind(PostgresLedgerRepository.ToSql(kind)));
        }

        foreach (SystemAccountRole role in Enum.GetValues<SystemAccountRole>())
        {
            Assert.Equal(role, PostgresLedgerRepository.ParseSystemRole(PostgresLedgerRepository.ToSql(role)));
        }

        foreach (PositionSide side in Enum.GetValues<PositionSide>())
        {
            Assert.Equal(side, PostgresLedgerRepository.ParsePositionSide(PostgresLedgerRepository.ToSql(side)));
        }

        foreach (LotStatus status in Enum.GetValues<LotStatus>())
        {
            Assert.Equal(status, PostgresLedgerRepository.ParseLotStatus(PostgresLedgerRepository.ToSql(status)));
        }

        foreach (SplitStatus status in Enum.GetValues<SplitStatus>())
        {
            Assert.Equal(status, PostgresLedgerRepository.ParseSplitStatus(PostgresLedgerRepository.ToSql(status)));
        }

        foreach (LedgerEntryKind kind in Enum.GetValues<LedgerEntryKind>())
        {
            Assert.False(string.IsNullOrWhiteSpace(PostgresLedgerRepository.ToSql(kind)));
        }
    }

    [Fact]
    public async Task LedgerMvcEndpointsSupportHtmxMorphCsrfValidationXssEscapingAndPlainEnglishCopy()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = new();
        StrategyId strategyId = StrategyId.New();

        ILedgerModule ledger = factory.Services.GetRequiredService<ILedgerModule>();
        Assert.True((await ledger.ProvisionBookAsync(
            new ProvisionBookRequest(strategyId, Currency.Usd, Money.UsdDollars(25), Money.UsdDollars(5)),
            ct)).IsSuccess);

        using HttpClient client = factory.CreateClient();

        // 1. Full-page GET renders plain English with Vary: HX-Request
        using HttpResponseMessage pageResponse = await client.GetAsync($"/strategies/{strategyId}/ledger", ct);
        Assert.Equal(HttpStatusCode.OK, pageResponse.StatusCode);
        Assert.Contains("HX-Request", pageResponse.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        string pageHtml = await pageResponse.Content.ReadAsStringAsync(ct);
        Assert.Contains("$20.00", pageHtml, StringComparison.Ordinal);
        Assert.Contains("$5.00", pageHtml, StringComparison.Ordinal);
        Assert.Contains("Money In", pageHtml, StringComparison.Ordinal);
        Assert.Contains("Money Out", pageHtml, StringComparison.Ordinal);
        foreach (string token in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(token, pageHtml, StringComparison.OrdinalIgnoreCase);
        }

        string csrfToken = ExtractAntiforgeryToken(pageHtml);

        // 2. htmx partial GET omits full HTML document wrapper
        using HttpRequestMessage partialReq = new(HttpMethod.Get, $"/strategies/{strategyId}/ledger");
        partialReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage partialResp = await client.SendAsync(partialReq, ct);
        Assert.Equal(HttpStatusCode.OK, partialResp.StatusCode);
        Assert.Contains("HX-Request", partialResp.Headers.Vary, StringComparer.OrdinalIgnoreCase);
        string partialHtml = await partialResp.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("<!DOCTYPE html>", partialHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("id=\"ledger-panel\"", partialHtml, StringComparison.Ordinal);

        // 3. POST without antiforgery token is rejected with 400 BadRequest
        using FormUrlEncodedContent noCsrfForm = new([
            new("Kind", "0"),
            new("AmountCents", "500"),
            new("Description", "Unauthorized deposit"),
        ]);
        using HttpResponseMessage missingCsrfResp = await client.PostAsync($"/strategies/{strategyId}/ledger/transfers", noCsrfForm, ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrfResp.StatusCode);

        // 4. Valid htmx transfer POST updates balance to $25.00 cash
        using HttpRequestMessage depositReq = new(HttpMethod.Post, $"/strategies/{strategyId}/ledger/transfers")
        {
            Content = new FormUrlEncodedContent([
                new("__RequestVerificationToken", csrfToken),
                new("Kind", "0"),
                new("AmountCents", "500"),
                new("Description", "Top up cash"),
            ]),
        };
        depositReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage depositResp = await client.SendAsync(depositReq, ct);
        Assert.Equal(HttpStatusCode.OK, depositResp.StatusCode);
        string depositHtml = await depositResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("$25.00", depositHtml, StringComparison.Ordinal);
        Assert.Contains("Transfer recorded.", depositHtml, StringComparison.Ordinal);

        // 5. Overdraft withdrawal returns 422 UnprocessableEntity
        using HttpRequestMessage overdraftReq = new(HttpMethod.Post, $"/strategies/{strategyId}/ledger/transfers")
        {
            Content = new FormUrlEncodedContent([
                new("__RequestVerificationToken", csrfToken),
                new("Kind", "1"),
                new("AmountCents", "999999"),
                new("Description", "Too large"),
            ]),
        };
        overdraftReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage overdraftResp = await client.SendAsync(overdraftReq, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overdraftResp.StatusCode);

        // 6. Sub-account creation escapes XSS payloads
        Result<IReadOnlyList<AccountTreeNodeDto>> tree = await ledger.GetAccountTreeAsync(strategyId, ct);
        AccountTreeNodeDto cashRoot = Assert.Single(tree.Value, a => a.SystemRole == SystemAccountRole.AvailableCash);
        using HttpRequestMessage subAcctReq = new(HttpMethod.Post, $"/strategies/{strategyId}/ledger/accounts")
        {
            Content = new FormUrlEncodedContent([
                new("__RequestVerificationToken", csrfToken),
                new("ParentAccountId", cashRoot.AccountId.ToString()),
                new("Code", "1015"),
                new("Name", "<script>alert(1)</script>"),
                new("Description", "XSS probe"),
            ]),
        };
        subAcctReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage subAcctResp = await client.SendAsync(subAcctReq, ct);
        Assert.Equal(HttpStatusCode.OK, subAcctResp.StatusCode);
        string subAcctHtml = await subAcctResp.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("<script>alert(1)</script>", subAcctHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", subAcctHtml, StringComparison.OrdinalIgnoreCase);

        // 7. Statement export POST succeeds
        using HttpRequestMessage exportReq = new(HttpMethod.Post, $"/strategies/{strategyId}/ledger/export")
        {
            Content = new FormUrlEncodedContent([
                new("__RequestVerificationToken", csrfToken),
            ]),
        };
        exportReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage exportResp = await client.SendAsync(exportReq, ct);
        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        string exportHtml = await exportResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Statement archive saved.", exportHtml, StringComparison.Ordinal);
    }
}
