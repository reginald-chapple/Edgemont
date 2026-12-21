using System.Text;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Research.Contracts;
using Edgemont.Modules.Research.Domain;
using Edgemont.Modules.Research.Gateways;
using Edgemont.Modules.Research.Persistence;
using Edgemont.Persistence;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Research.Application;

/// <summary>
/// Application orchestrator for Grounded Playbook Research &amp; File/Note Imports.
/// Coordinates local search lookup, structured public-data auto-fill, and traversal-safe
/// note/file archiving to private object storage (<see cref="IArtifactObjectStore"/>).
/// </summary>
public sealed class ResearchModuleService : IResearchModule
{
    private readonly IMarketEventsModule _marketEvents;
    private readonly IPlaybooksModule _playbooks;
    private readonly ISearchGateway _searchGateway;
    private readonly ILiveFeedGateway _liveFeedGateway;
    private readonly IArtifactObjectStore _objectStore;
    private readonly IResearchRepository _repository;
    private readonly IClock _clock;

    /// <summary>Initializes a new instance of <see cref="ResearchModuleService"/>.</summary>
    public ResearchModuleService(
        IMarketEventsModule marketEvents,
        IPlaybooksModule playbooks,
        ISearchGateway searchGateway,
        ILiveFeedGateway liveFeedGateway,
        IArtifactObjectStore objectStore,
        IResearchRepository repository,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(marketEvents);
        ArgumentNullException.ThrowIfNull(playbooks);
        ArgumentNullException.ThrowIfNull(searchGateway);
        ArgumentNullException.ThrowIfNull(liveFeedGateway);
        ArgumentNullException.ThrowIfNull(objectStore);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);

        _marketEvents = marketEvents;
        _playbooks = playbooks;
        _searchGateway = searchGateway;
        _liveFeedGateway = liveFeedGateway;
        _objectStore = objectStore;
        _repository = repository;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Result<ResearchBriefDto>> LookUpCurrentDataAsync(
        SearchResearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<MarketEventDto> evRes = await _marketEvents
            .GetEventAsync(request.MarketEventId, cancellationToken)
            .ConfigureAwait(false);
        if (evRes.IsFailure)
        {
            return Result<ResearchBriefDto>.Failure(evRes.Error!);
        }

        string scopeKey = string.IsNullOrWhiteSpace(request.ScopeKey)
            ? "overview"
            : ResearchSanitizer.CleanPlainText(request.ScopeKey, 64);

        string queryText = !string.IsNullOrWhiteSpace(request.CustomQuery)
            ? ResearchSanitizer.CleanPlainText(request.CustomQuery, 240)
            : ResearchSanitizer.CleanPlainText($"{evRes.Value.Title} {evRes.Value.MatchedDomain.ToDisplayLabel()} latest data", 240);

        SearchGatewayResult searchRes = await _searchGateway
            .SearchAsync(queryText, maxResults: 5, cancellationToken)
            .ConfigureAwait(false);

        // Defense in depth: re-validate every citation URL strictly to http:// or https://
        List<ResearchCitationDto> safeSources = [];
        foreach (ResearchCitationDto cite in searchRes.Citations)
        {
            string? safeUrl = ResearchSanitizer.SanitizeCitationUrl(cite.Url);
            if (safeUrl is null)
            {
                continue;
            }

            safeSources.Add(cite with
            {
                Title = ResearchSanitizer.CleanPlainText(cite.Title, 180),
                Url = safeUrl,
                Snippet = ResearchSanitizer.CleanPlainText(cite.Snippet, 320),
                SourceName = ResearchSanitizer.CleanPlainText(cite.SourceName, 120),
            });
        }

        DateTimeOffset now = _clock.UtcNow;
        ResearchBriefDto brief = new(
            BriefId: Guid.CreateVersion7(),
            StrategyId: request.StrategyId,
            MarketEventId: request.MarketEventId,
            ScopeKey: scopeKey,
            QueryText: queryText,
            SummaryText: searchRes.SummaryText,
            SuggestedValue: null,
            Sources: safeSources,
            UsedOfflineFallback: searchRes.UsedOfflineFallback,
            CreatedAt: now,
            UpdatedAt: now);

        ResearchBriefDto saved = await _repository.UpsertBriefAsync(brief, cancellationToken).ConfigureAwait(false);
        return Result<ResearchBriefDto>.Success(saved);
    }

    /// <inheritdoc />
    public async Task<Result<AutoFillResultDto>> AutoFillLatestNumbersAsync(
        StrategyId strategyId,
        MarketEventId marketEventId,
        CancellationToken cancellationToken = default)
    {
        Result<MarketEventDto> evRes = await _marketEvents
            .GetEventAsync(marketEventId, cancellationToken)
            .ConfigureAwait(false);
        if (evRes.IsFailure)
        {
            return Result<AutoFillResultDto>.Failure(evRes.Error!);
        }

        PlaybookSpecificationDto spec = _playbooks.GetSpecification(evRes.Value.EffectiveArchetype);
        AutoFillResultDto autoFill = await _liveFeedGateway
            .FetchAutoFillAsync(evRes.Value, spec, cancellationToken)
            .ConfigureAwait(false);

        return Result<AutoFillResultDto>.Success(autoFill);
    }

    /// <inheritdoc />
    public async Task<Result<ResearchAttachmentDto>> ImportNotesOrFileAsync(
        ImportNotesOrFileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<MarketEventDto> evRes = await _marketEvents
            .GetEventAsync(request.MarketEventId, cancellationToken)
            .ConfigureAwait(false);
        if (evRes.IsFailure)
        {
            return Result<ResearchAttachmentDto>.Failure(evRes.Error!);
        }

        bool hasFile = request.FileBytes.Length > 0;
        bool hasNotes = !string.IsNullOrWhiteSpace(request.PastedNotes);
        if (!hasFile && !hasNotes)
        {
            return Result<ResearchAttachmentDto>.Failure(
                DomainError.Validation("research.empty_import", "Please paste research notes or select a text/CSV file to import."));
        }

        string displayFilename;
        string safeExtension;
        string normalizedMime;
        byte[] rawPayload;
        string textForExtraction;

        if (hasFile)
        {
            if (request.FileBytes.Length > ResearchSanitizer.MaxImportBytes)
            {
                return Result<ResearchAttachmentDto>.Failure(
                    DomainError.Validation("research.file_too_large", "Uploaded file exceeds the 2 MB maximum size limit."));
            }

            displayFilename = ResearchSanitizer.SanitizeDisplayFilename(request.FileName);
            Result<(string SafeExtension, string NormalizedMimeType)> typeCheck =
                ResearchSanitizer.ValidateUploadType(displayFilename, request.ContentType);
            if (typeCheck.IsFailure)
            {
                return Result<ResearchAttachmentDto>.Failure(typeCheck.Error!);
            }

            (safeExtension, normalizedMime) = typeCheck.Value;
            rawPayload = request.FileBytes.ToArray();
            textForExtraction = Encoding.UTF8.GetString(rawPayload);
        }
        else
        {
            string notes = request.PastedNotes!.Trim();
            rawPayload = Encoding.UTF8.GetBytes(notes);
            if (rawPayload.Length > ResearchSanitizer.MaxImportBytes)
            {
                return Result<ResearchAttachmentDto>.Failure(
                    DomainError.Validation("research.notes_too_large", "Pasted notes exceed the 2 MB maximum size limit."));
            }

            displayFilename = "pasted-notes.txt";
            safeExtension = ".txt";
            normalizedMime = "text/plain";
            textForExtraction = notes;
        }

        Guid attachmentId = Guid.CreateVersion7();
        string objectKey = ResearchSanitizer.BuildUuidObjectKey(
            request.StrategyId,
            request.PlanPickId,
            attachmentId,
            safeExtension);

        Result putRes = await _objectStore
            .PutBytesAsync(objectKey, normalizedMime, rawPayload, cancellationToken)
            .ConfigureAwait(false);
        if (putRes.IsFailure)
        {
            return Result<ResearchAttachmentDto>.Failure(putRes.Error!);
        }

        PlaybookSpecificationDto spec = _playbooks.GetSpecification(evRes.Value.EffectiveArchetype);
        IReadOnlyDictionary<string, double> parsedValues = NotesAndCsvExtractor.ExtractValues(textForExtraction, spec);

        ResearchAttachmentDto attachment = new(
            AttachmentId: attachmentId,
            StrategyId: request.StrategyId,
            MarketEventId: request.MarketEventId,
            PlanPickId: request.PlanPickId,
            ObjectKey: objectKey,
            OriginalFilename: displayFilename,
            ContentType: normalizedMime,
            SizeBytes: rawPayload.LongLength,
            ParsedValues: parsedValues,
            CreatedAt: _clock.UtcNow);

        ResearchAttachmentDto saved = await _repository
            .InsertAttachmentAsync(attachment, cancellationToken)
            .ConfigureAwait(false);

        return Result<ResearchAttachmentDto>.Success(saved);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ResearchBriefDto>>> ListBriefsForEventAsync(
        MarketEventId marketEventId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ResearchBriefDto> list = await _repository
            .ListBriefsByEventAsync(marketEventId, cancellationToken)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<ResearchBriefDto>>.Success(list);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ResearchAttachmentDto>>> ListAttachmentsForPickAsync(
        PlanPickId planPickId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ResearchAttachmentDto> list = await _repository
            .ListAttachmentsByPickAsync(planPickId, cancellationToken)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<ResearchAttachmentDto>>.Success(list);
    }

    /// <inheritdoc />
    public async Task<Result<byte[]>> ReadArchivedAttachmentAsync(
        Guid attachmentId,
        CancellationToken cancellationToken = default)
    {
        ResearchAttachmentDto? meta = await _repository
            .GetAttachmentAsync(attachmentId, cancellationToken)
            .ConfigureAwait(false);
        if (meta is null)
        {
            return Result<byte[]>.Failure(
                DomainError.NotFound("research.attachment_not_found", "Research attachment was not found."));
        }

        return await _objectStore.GetBytesAsync(meta.ObjectKey, cancellationToken).ConfigureAwait(false);
    }
}
