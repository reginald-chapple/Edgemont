using Edgemont.Host.Models;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for the Strategy Trading Ledger (<c>/strategies/{strategyId}/ledger</c>).
/// </summary>
[Route("strategies/{strategyId:guid}/ledger")]
public sealed class LedgerController : Controller
{
    private readonly ILedgerModule _ledger;

    /// <summary>
    /// Initializes a new instance of <see cref="LedgerController"/>.
    /// </summary>
    /// <param name="ledger">Ledger module port.</param>
    public LedgerController(ILedgerModule ledger)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        _ledger = ledger;
    }

    /// <summary>
    /// Renders the full Strategy Ledger page (or the <c>_LedgerPanel</c> partial when requested by htmx 4).
    /// </summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(Guid strategyId, CancellationToken cancellationToken)
    {
        StrategyId id = new(strategyId);
        LedgerPageViewModel? vm = await LoadViewModelAsync(id, null, null, cancellationToken).ConfigureAwait(false);
        if (vm is null)
        {
            return NotFound();
        }

        return IsHtmxRequest() ? PartialView("_LedgerPanel", vm) : View(vm);
    }

    /// <summary>
    /// Posts a balanced deposit, withdrawal, or reserve transfer and returns an updated <c>_LedgerPanel</c>.
    /// </summary>
    [HttpPost("transfers")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordTransfer(
        Guid strategyId,
        [FromForm] CapitalTransferFormInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId id = new(strategyId);

        Result<StrategyBalancesDto> balCheck = await _ledger.GetStrategyBalancesAsync(id, cancellationToken).ConfigureAwait(false);
        if (balCheck.IsFailure)
        {
            return NotFound();
        }

        string desc = string.IsNullOrWhiteSpace(input.Description) ? "Capital transfer" : input.Description.Trim();
        Result<TransactionId> result = await _ledger.RecordCapitalTransferAsync(
            new CapitalTransferRequest(id, input.Kind, new Money(input.AmountCents, balCheck.Value.Currency), desc),
            cancellationToken).ConfigureAwait(false);

        LedgerPageViewModel? vm = await LoadViewModelAsync(
            id,
            result.IsSuccess ? "Transfer recorded." : null,
            result.IsFailure ? result.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (result.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_LedgerPanel", vm) : View("Index", vm);
    }

    /// <summary>
    /// Creates a custom child sub-account under an existing parent account.
    /// </summary>
    [HttpPost("accounts")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSubAccount(
        Guid strategyId,
        [FromForm] CreateSubAccountFormInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId id = new(strategyId);

        Result<AccountTreeNodeDto> result = await _ledger.CreateSubAccountAsync(
            new CreateSubAccountRequest(id, new AccountId(input.ParentAccountId), input.Code, input.Name, input.Description),
            cancellationToken).ConfigureAwait(false);

        LedgerPageViewModel? vm = await LoadViewModelAsync(
            id,
            result.IsSuccess ? $"Added sub-account \"{result.Value.Name}\"." : null,
            result.IsFailure ? result.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (result.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_LedgerPanel", vm) : View("Index", vm);
    }

    /// <summary>
    /// Archives an immutable plain-English CSV statement snapshot for the Strategy into private storage
    /// and returns an updated <c>_LedgerPanel</c>.
    /// </summary>
    [HttpPost("export")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExportStatement(
        Guid strategyId,
        CancellationToken cancellationToken)
    {
        StrategyId id = new(strategyId);
        Result<string> result = await _ledger.ExportStatementArchiveAsync(id, cancellationToken).ConfigureAwait(false);

        LedgerPageViewModel? vm = await LoadViewModelAsync(
            id,
            result.IsSuccess ? "Statement archive saved." : null,
            result.IsFailure ? result.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (result.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_LedgerPanel", vm) : View("Index", vm);
    }

    private async Task<LedgerPageViewModel?> LoadViewModelAsync(
        StrategyId id,
        string? notice,
        string? error,
        CancellationToken cancellationToken)
    {
        Result<StrategyBalancesDto> balances = await _ledger.GetStrategyBalancesAsync(id, cancellationToken).ConfigureAwait(false);
        if (balances.IsFailure)
        {
            return null;
        }

        Result<IReadOnlyList<AccountTreeNodeDto>> accounts = await _ledger.GetAccountTreeAsync(id, cancellationToken).ConfigureAwait(false);
        Result<IReadOnlyList<LedgerRegisterRowDto>> rows = await _ledger.GetRegisterRowsAsync(id, 100, cancellationToken).ConfigureAwait(false);
        Result<IReadOnlyList<PositionLotDto>> lots = await _ledger.GetPositionLotsAsync(id, cancellationToken).ConfigureAwait(false);

        return new LedgerPageViewModel(
            id,
            balances.Value,
            accounts.IsSuccess ? accounts.Value : [],
            rows.IsSuccess ? rows.Value : [],
            lots.IsSuccess ? lots.Value : [],
            notice,
            error);
    }

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
