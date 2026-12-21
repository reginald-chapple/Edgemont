using Edgemont.Host.Models;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for Active Trades, Early Sales, Event-Deadline Settlements,
/// and the calibrated Forecast Track Record page.
/// </summary>
[Route("strategies/{strategyId:guid}")]
public sealed class SettlementsController : Controller
{
    private readonly IStrategiesModule _strategies;
    private readonly ILedgerModule _ledger;
    private readonly ISettlementsModule _settlements;

    /// <summary>Initializes a new instance of <see cref="SettlementsController"/>.</summary>
    public SettlementsController(
        IStrategiesModule strategies,
        ILedgerModule ledger,
        ISettlementsModule settlements)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settlements);

        _strategies = strategies;
        _ledger = ledger;
        _settlements = settlements;
    }

    /// <summary>Renders the Active Trades, Early Sale, and Settlement workspace.</summary>
    [HttpGet("trades")]
    public async Task<IActionResult> Index(Guid strategyId, CancellationToken cancellationToken = default)
    {
        ActiveTradesPageViewModel? vm = await LoadActiveTradesAsync(
            new StrategyId(strategyId),
            null,
            null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        return IsHtmxRequest() ? PartialView("_ActiveTradesPanel", vm) : View(vm);
    }

    /// <summary>Records a confirmed partial or full early sale against an open lot.</summary>
    [HttpPost("trades/{lotId:guid}/sell")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordEarlySale(
        Guid strategyId,
        Guid lotId,
        [FromForm] EarlySaleFormInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId sId = new(strategyId);

        long priceCents = (long)Math.Round(input.SalePriceDollars * 100m, MidpointRounding.AwayFromZero);
        long feeCents = (long)Math.Round(input.FeeDollars * 100m, MidpointRounding.AwayFromZero);

        Result<RecordEarlySaleResultDto> res = await _settlements.RecordEarlySaleAsync(
            new RecordEarlySaleRequest(
                StrategyId: sId,
                LotId: new LotId(lotId),
                ContractsSold: input.ContractsSold,
                SalePricePerContract: new Money(priceCents, Currency.Usd),
                Fee: new Money(feeCents, Currency.Usd)),
            cancellationToken).ConfigureAwait(false);

        string? notice = res.IsSuccess
            ? res.Value.StrategyGoalReached
                ? "Early sale recorded! Your Strategy has reached its financial goal."
                : "Early sale recorded and proceeds released to Available Cash."
            : null;

        ActiveTradesPageViewModel? vm = await LoadActiveTradesAsync(
            sId,
            notice,
            res.IsFailure ? res.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (res.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_ActiveTradesPanel", vm) : View("Index", vm);
    }

    /// <summary>Idempotently stages a pending deadline settlement for an open position lot.</summary>
    [HttpPost("trades/{lotId:guid}/stage-settlement")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StageSettlement(
        Guid strategyId,
        Guid lotId,
        [FromForm] StageSettlementFormInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId sId = new(strategyId);

        PositionSide outcome = string.Equals(input.ResolvedOutcome, "no", StringComparison.OrdinalIgnoreCase)
            ? PositionSide.No
            : PositionSide.Yes;
        long feeCents = (long)Math.Round(Math.Max(0m, input.FeeDollars) * 100m, MidpointRounding.AwayFromZero);

        Result<SettlementEventDto> res = await _settlements.StageDeadlineSettlementAsync(
            new StageDeadlineSettlementRequest(
                StrategyId: sId,
                LotId: new LotId(lotId),
                ResolvedOutcome: outcome,
                SettlementFee: new Money(feeCents, Currency.Usd)),
            cancellationToken).ConfigureAwait(false);

        ActiveTradesPageViewModel? vm = await LoadActiveTradesAsync(
            sId,
            res.IsSuccess ? "Deadline settlement staged. Review the payout and click Confirm Settlement to finalize." : null,
            res.IsFailure ? res.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (res.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_ActiveTradesPanel", vm) : View("Index", vm);
    }

    /// <summary>Idempotently confirms a staged deadline settlement, scores Track Record, and updates Goal Reached status.</summary>
    [HttpPost("trades/{lotId:guid}/confirm-settlement")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmSettlement(
        Guid strategyId,
        Guid lotId,
        CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);

        Result<ConfirmDeadlineSettlementResultDto> res = await _settlements
            .ConfirmDeadlineSettlementAsync(sId, new LotId(lotId), cancellationToken)
            .ConfigureAwait(false);

        string? notice = null;
        if (res.IsSuccess)
        {
            string scoreNote = res.Value.AccuracyScore is not null
                ? $" Track Record: {res.Value.AccuracyScore.VerdictLabel} ({res.Value.AccuracyScore.AccuracyScore:0.1}/100)."
                : string.Empty;
            string goalNote = res.Value.StrategyGoalReached ? " Strategy Goal Reached!" : string.Empty;
            notice = $"Settlement confirmed and cash released.{scoreNote}{goalNote}";
        }

        ActiveTradesPageViewModel? vm = await LoadActiveTradesAsync(
            sId,
            notice,
            res.IsFailure ? res.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (res.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_ActiveTradesPanel", vm) : View("Index", vm);
    }

    /// <summary>Renders the Strategy's calibrated Forecast Track Record page.</summary>
    [HttpGet("track-record")]
    public async Task<IActionResult> TrackRecord(Guid strategyId, CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);
        Result<StrategyDetailDto> stratRes = await _strategies
            .GetStrategyAsync(sId, cancellationToken)
            .ConfigureAwait(false);
        if (stratRes.IsFailure)
        {
            return NotFound();
        }

        Result<TrackRecordSummaryDto> trRes = await _settlements
            .GetTrackRecordAsync(sId, cancellationToken)
            .ConfigureAwait(false);

        TrackRecordPageViewModel vm = new(
            stratRes.Value,
            trRes.IsSuccess ? trRes.Value : new TrackRecordSummaryDto(sId, 0, 0.0, null, 0, []));

        return View(vm);
    }

    private async Task<ActiveTradesPageViewModel?> LoadActiveTradesAsync(
        StrategyId strategyId,
        string? notice,
        string? error,
        CancellationToken cancellationToken)
    {
        Result<StrategyDetailDto> stratRes = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (stratRes.IsFailure)
        {
            return null;
        }

        Result<IReadOnlyList<PositionLotDto>> lotsRes = await _ledger
            .GetPositionLotsAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        Result<IReadOnlyList<SettlementEventDto>> setRes = await _settlements
            .ListSettlementsForStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);

        return new ActiveTradesPageViewModel(
            Strategy: stratRes.Value,
            Lots: lotsRes.IsSuccess ? lotsRes.Value : [],
            Settlements: setRes.IsSuccess ? setRes.Value : [],
            Notice: notice,
            Error: error);
    }

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
