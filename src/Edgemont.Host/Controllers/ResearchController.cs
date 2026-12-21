using Edgemont.Host.Models;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Research.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for Playbook step research assistants
/// (<c>/strategies/{strategyId}/picks/{pickId}/research</c>):
/// Look Up Current Data, Auto-Fill Latest Numbers, and Import Notes or File.
/// </summary>
[Route("strategies/{strategyId:guid}/picks/{pickId:guid}/research")]
public sealed class ResearchController : Controller
{
    private readonly IPlanningModule _planning;
    private readonly IMarketEventsModule _marketEvents;
    private readonly IPlaybooksModule _playbooks;
    private readonly IResearchModule _research;

    /// <summary>Initializes a new instance of <see cref="ResearchController"/>.</summary>
    public ResearchController(
        IPlanningModule planning,
        IMarketEventsModule marketEvents,
        IPlaybooksModule playbooks,
        IResearchModule research)
    {
        ArgumentNullException.ThrowIfNull(planning);
        ArgumentNullException.ThrowIfNull(marketEvents);
        ArgumentNullException.ThrowIfNull(playbooks);
        ArgumentNullException.ThrowIfNull(research);

        _planning = planning;
        _marketEvents = marketEvents;
        _playbooks = playbooks;
        _research = research;
    }

    /// <summary>Renders the Playbook research &amp; import assistant panel.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Panel(Guid strategyId, Guid pickId, CancellationToken cancellationToken = default)
    {
        ResearchAssistantViewModel? vm = await LoadViewModelAsync(
            new StrategyId(strategyId),
            new PlanPickId(pickId),
            null,
            null,
            cancellationToken).ConfigureAwait(false);

        return vm is null ? NotFound() : PartialView("_ResearchPanel", vm);
    }

    /// <summary>Runs a grounded local web lookup and caches validated citations.</summary>
    [HttpPost("lookup")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> LookUp(
        Guid strategyId,
        Guid pickId,
        [FromForm] ResearchLookupFormInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        MarketEventDto? ev = await ResolvePickEventAsync(sId, pId, cancellationToken).ConfigureAwait(false);
        if (ev is null)
        {
            return NotFound();
        }

        Result<ResearchBriefDto> res = await _research.LookUpCurrentDataAsync(
            new SearchResearchRequest(sId, ev.Id, input.ScopeKey ?? "overview", input.Query),
            cancellationToken).ConfigureAwait(false);

        ResearchAssistantViewModel? vm = await LoadViewModelAsync(
            sId,
            pId,
            notice: res.IsSuccess ? res.Value.SummaryText : null,
            error: res.IsFailure ? res.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (res.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return PartialView("_ResearchPanel", vm);
    }

    /// <summary>Auto-fills grounded public-data numbers into the pick's Playbook draft and recalculates.</summary>
    [HttpPost("autofill")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AutoFill(
        Guid strategyId,
        Guid pickId,
        CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        MarketEventDto? ev = await ResolvePickEventAsync(sId, pId, cancellationToken).ConfigureAwait(false);
        if (ev is null)
        {
            return NotFound();
        }

        Result<AutoFillResultDto> fillRes = await _research
            .AutoFillLatestNumbersAsync(sId, ev.Id, cancellationToken)
            .ConfigureAwait(false);

        string? notice = null;
        string? error = null;
        if (fillRes.IsSuccess)
        {
            await _playbooks
                .RunPlaybookAsync(new RunPlaybookRequest(sId, pId, fillRes.Value.SuggestedInputs), cancellationToken)
                .ConfigureAwait(false);
            notice = fillRes.Value.SummaryText;
        }
        else
        {
            error = fillRes.Error!.Message;
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        ResearchAssistantViewModel? vm = await LoadViewModelAsync(sId, pId, notice, error, cancellationToken).ConfigureAwait(false);
        return vm is null ? NotFound() : PartialView("_ResearchPanel", vm);
    }

    /// <summary>Imports pasted notes or a validated text/CSV/Markdown/JSON file into private storage and extracts numbers.</summary>
    [HttpPost("import")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Import(
        Guid strategyId,
        Guid pickId,
        IFormFile? file,
        [FromForm] string? pastedNotes,
        CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        MarketEventDto? ev = await ResolvePickEventAsync(sId, pId, cancellationToken).ConfigureAwait(false);
        if (ev is null)
        {
            return NotFound();
        }

        byte[] fileBytes = [];
        if (file is not null && file.Length > 0)
        {
            using MemoryStream ms = new();
            await file.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            fileBytes = ms.ToArray();
        }

        Result<ResearchAttachmentDto> importRes = await _research.ImportNotesOrFileAsync(
            new ImportNotesOrFileRequest(
                StrategyId: sId,
                MarketEventId: ev.Id,
                PlanPickId: pId,
                FileName: file?.FileName,
                ContentType: file?.ContentType,
                FileBytes: fileBytes,
                PastedNotes: pastedNotes),
            cancellationToken).ConfigureAwait(false);

        string? notice = null;
        string? error = null;
        if (importRes.IsSuccess)
        {
            if (importRes.Value.ParsedValues.Count > 0)
            {
                await _playbooks
                    .RunPlaybookAsync(new RunPlaybookRequest(sId, pId, importRes.Value.ParsedValues), cancellationToken)
                    .ConfigureAwait(false);
                notice = $"Imported \"{importRes.Value.OriginalFilename}\" and applied {importRes.Value.ParsedValues.Count} matching Playbook value(s).";
            }
            else
            {
                notice = $"Archived \"{importRes.Value.OriginalFilename}\" safely with your research notes.";
            }
        }
        else
        {
            error = importRes.Error!.Message;
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        ResearchAssistantViewModel? vm = await LoadViewModelAsync(sId, pId, notice, error, cancellationToken).ConfigureAwait(false);
        return vm is null ? NotFound() : PartialView("_ResearchPanel", vm);
    }

    private async Task<MarketEventDto?> ResolvePickEventAsync(
        StrategyId strategyId,
        PlanPickId pickId,
        CancellationToken cancellationToken)
    {
        Result<StrategyPlanDto?> activePlanRes = await _planning
            .GetActivePlanAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        PlanPickDto? pick = activePlanRes.IsSuccess
            ? activePlanRes.Value?.Picks.FirstOrDefault(p => p.PickId == pickId)
            : null;
        if (pick is null)
        {
            return null;
        }

        Result<MarketEventDto> evRes = await _marketEvents
            .GetEventAsync(pick.MarketEventId, cancellationToken)
            .ConfigureAwait(false);
        return evRes.IsSuccess ? evRes.Value : null;
    }

    private async Task<ResearchAssistantViewModel?> LoadViewModelAsync(
        StrategyId strategyId,
        PlanPickId pickId,
        string? notice,
        string? error,
        CancellationToken cancellationToken)
    {
        MarketEventDto? ev = await ResolvePickEventAsync(strategyId, pickId, cancellationToken).ConfigureAwait(false);
        if (ev is null)
        {
            return null;
        }

        Result<IReadOnlyList<ResearchBriefDto>> briefsRes = await _research
            .ListBriefsForEventAsync(ev.Id, cancellationToken)
            .ConfigureAwait(false);
        Result<IReadOnlyList<ResearchAttachmentDto>> attRes = await _research
            .ListAttachmentsForPickAsync(pickId, cancellationToken)
            .ConfigureAwait(false);

        return new ResearchAssistantViewModel(
            StrategyId: strategyId,
            PickId: pickId,
            MarketEvent: ev,
            Briefs: briefsRes.IsSuccess ? briefsRes.Value : [],
            Attachments: attRes.IsSuccess ? attRes.Value : [],
            Notice: notice,
            Error: error);
    }
}
