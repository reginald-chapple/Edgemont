using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Contracts;

/// <summary>
/// Plain-English input field specification for a Guided Event Playbook form.
/// </summary>
/// <param name="Key">Stable snake_case parameter key stored in <c>inputs_json</c>.</param>
/// <param name="Label">Plain-English form label.</param>
/// <param name="HelpText">Plain-English guidance explaining what number to enter.</param>
/// <param name="Kind">Input presentation kind.</param>
/// <param name="DefaultValue">Sensible starting value.</param>
/// <param name="MinValue">Minimum allowed value.</param>
/// <param name="MaxValue">Maximum allowed value.</param>
/// <param name="Step">Suggested UI step increment.</param>
public sealed record PlaybookFieldSpecDto(
    string Key,
    string Label,
    string HelpText,
    PlaybookFieldKind Kind,
    double DefaultValue,
    double MinValue,
    double MaxValue,
    double Step);

/// <summary>
/// Complete plain-English Guided Playbook specification for one of the 14 forecasting archetypes.
/// </summary>
/// <param name="Archetype">Matching forecasting archetype.</param>
/// <param name="Title">Plain-English Playbook title.</param>
/// <param name="PlainEnglishSummary">Brief explanation of how this Playbook estimates probabilities.</param>
/// <param name="GuidancePrompt">Actionable prompt guiding the user's research.</param>
/// <param name="Fields">Ordered list of plain-English input fields.</param>
public sealed record PlaybookSpecificationDto(
    ArchetypeSlug Archetype,
    string Title,
    string PlainEnglishSummary,
    string GuidancePrompt,
    IReadOnlyList<PlaybookFieldSpecDto> Fields);

/// <summary>
/// Per-contract probability comparison between the user's calibrated Playbook estimate
/// and the venue's fee-adjusted market price.
/// </summary>
public sealed record PlaybookOptionAnalysisDto(
    string MarketTicker,
    string Label,
    double ForecastProbability,
    double MarketImpliedProbability,
    double EdgePoints,
    ushort YesBidBps,
    ushort YesAskBps,
    ushort NoBidBps,
    ushort NoAskBps,
    double EffectiveYesAsk,
    double EffectiveNoAsk,
    Money EstimatedEntryFeePerContract);

/// <summary>
/// Order-book depth and volume-weighted average price slippage verification for a proposed whole-contract order.
/// </summary>
public sealed record OrderBookSlippageCheckDto(
    bool UsedLiveOrderBook,
    long RequestedContracts,
    long TopOfBookAvailableContracts,
    long FillableContracts,
    ushort TopOfBookPriceBps,
    ushort EffectiveVwapPriceBps,
    int SlippageBps,
    bool ExceedsTopOfBookDepth,
    string Summary);

/// <summary>
/// Envelope-bounded whole-contract trade recommendation with all-in capital ROI and slippage check.
/// </summary>
public sealed record TradeRecommendationDto(
    string MarketTicker,
    string OptionLabel,
    PositionSide Side,
    int Contracts,
    Money UnitCost,
    Money EstimatedFee,
    Money TotalCost,
    Money MaxNetProfitIfWin,
    double ExpectedRoiPercent,
    double ModelProbability,
    double MarketBreakEvenProbability,
    OrderBookSlippageCheckDto SlippageCheck);

/// <summary>
/// Persisted Guided Playbook forecast record mapped to migration <c>0006_playbook_forecasts.sql</c>.
/// </summary>
public sealed record PlaybookForecastDto(
    ForecastId ForecastId,
    StrategyId StrategyId,
    PlanId PlanId,
    PlanPickId PlanPickId,
    MarketEventId MarketEventId,
    ArchetypeSlug ArchetypeSlug,
    Currency Currency,
    IReadOnlyDictionary<string, double> Inputs,
    IReadOnlyList<PlaybookOptionAnalysisDto> Options,
    IReadOnlyList<TradeRecommendationDto> Recommendations,
    bool MarginAdjusted,
    string SummaryText,
    PlaybookAction RecommendedAction,
    Money EffectiveEnvelope,
    string? RecommendedTicker,
    PositionSide? RecommendedSide,
    int RecommendedContracts,
    Money RecommendedUnitCost,
    Money RecommendedFee,
    Money RecommendedTotalCost,
    LotId? ConfirmedLotId,
    TransactionId? ConfirmedTransactionId,
    PlaybookForecastStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Request to run or recalculate a Guided Playbook for an approved Plan pick.
/// </summary>
/// <param name="StrategyId">Owning Strategy identifier.</param>
/// <param name="PlanPickId">Target pick inside the Strategy's active Goal Plan.</param>
/// <param name="Inputs">Plain-English numeric inputs keyed by <see cref="PlaybookFieldSpecDto.Key"/>.</param>
/// <param name="FetchOrderBookForSlippage">When <c>true</c>, fetches on-demand order-book depth for slippage checks.</param>
public sealed record RunPlaybookRequest(
    StrategyId StrategyId,
    PlanPickId PlanPickId,
    IReadOnlyDictionary<string, double> Inputs,
    bool FetchOrderBookForSlippage = true);

/// <summary>
/// Request to confirm a Playbook trade, opening a Trading Ledger position lot and marking the Plan pick entered.
/// </summary>
/// <param name="StrategyId">Owning Strategy identifier.</param>
/// <param name="PlanPickId">Target pick inside the Strategy's active Goal Plan.</param>
/// <param name="OverrideTicker">Optional contract ticker override (defaults to the saved recommendation).</param>
/// <param name="OverrideSide">Optional contract side override (defaults to the saved recommendation).</param>
/// <param name="OverrideContracts">Optional whole-contract quantity override (strictly bounded by effective envelope).</param>
public sealed record ConfirmPlaybookTradeRequest(
    StrategyId StrategyId,
    PlanPickId PlanPickId,
    string? OverrideTicker = null,
    PositionSide? OverrideSide = null,
    int? OverrideContracts = null);

/// <summary>
/// Result of confirming a Playbook trade across the Trading Ledger and Goal Plan.
/// </summary>
public sealed record ConfirmPlaybookTradeResultDto(
    PlaybookForecastDto Forecast,
    LotId LotId,
    TransactionId TransactionId,
    Money TotalCost,
    Money RemainingEnvelope);

/// <summary>
/// Public cross-module port for the Guided Event Playbooks &amp; Envelope-Bounded Option Sizing bounded context.
/// </summary>
public interface IPlaybooksModule
{
    /// <summary>Returns the plain-English Playbook specification for <paramref name="archetype"/>.</summary>
    PlaybookSpecificationDto GetSpecification(ArchetypeSlug archetype);

    /// <summary>Returns all 14 plain-English Playbook specifications.</summary>
    IReadOnlyList<PlaybookSpecificationDto> ListAllSpecifications();

    /// <summary>
    /// Runs or recalculates the Guided Playbook for an approved Plan pick, invoking the native
    /// probability and odds engine to produce calibrated probabilities, fee-adjusted option sizing
    /// strictly inside the effective envelope, and order-book slippage diagnostics.
    /// </summary>
    Task<Result<PlaybookForecastDto>> RunPlaybookAsync(
        RunPlaybookRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Retrieves the saved Playbook forecast for <paramref name="planPickId"/>, or <c>null</c> if none exists.</summary>
    Task<Result<PlaybookForecastDto?>> GetForecastForPickAsync(
        PlanPickId planPickId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists all saved Playbook forecasts for <paramref name="strategyId"/> ordered by most recently updated.</summary>
    Task<Result<IReadOnlyList<PlaybookForecastDto>>> ListForecastsForStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirms the recommended (or user-adjusted) whole-contract trade strictly within
    /// <c>min(pick_remaining_envelope, available_cash, max_per_event)</c>, opening a Trading Ledger
    /// position lot and marking the active Plan pick entered.
    /// </summary>
    Task<Result<ConfirmPlaybookTradeResultDto>> ConfirmTradeAsync(
        ConfirmPlaybookTradeRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the pick's Playbook forecast as skipped and releases the pick's unused budget envelope
    /// back to the Strategy's active Goal Plan.
    /// </summary>
    Task<Result<PlaybookForecastDto>> SkipAndRebalanceAsync(
        StrategyId strategyId,
        PlanPickId planPickId,
        CancellationToken cancellationToken = default);
}
