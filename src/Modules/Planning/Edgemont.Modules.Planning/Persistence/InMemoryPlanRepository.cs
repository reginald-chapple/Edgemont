using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Planning.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="IPlanRepository"/> enforcing all PostgreSQL 19 migration <c>0005</c> invariants:
/// at most one active plan per Strategy, unique pick event ID and normalized ticker per plan,
/// append-only revision history, and strict approval firewall before any pick execution.
/// </summary>
public sealed class InMemoryPlanRepository : IPlanRepository
{
    private readonly Lock _gate = new();
    private readonly Dictionary<PlanId, StoredPlanRecord> _plans = [];
    private readonly Dictionary<PlanPickId, PlanId> _pickToPlan = [];

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto>> SaveDraftAsync(
        StrategyPlanDto draftPlan,
        IReadOnlyDictionary<PlanPosture, SolvedPostureBundle> postureBundles,
        string triggerReason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftPlan);
        ArgumentNullException.ThrowIfNull(postureBundles);
        cancellationToken.ThrowIfCancellationRequested();

        Result uniqueCheck = ValidatePickUniqueness(draftPlan.Picks);
        if (uniqueCheck.IsFailure)
        {
            return Task.FromResult(Result<StrategyPlanDto>.Failure(uniqueCheck.Error!));
        }

        lock (_gate)
        {
            StoredPlanRecord rec = new(
                draftPlan,
                new Dictionary<PlanPosture, SolvedPostureBundle>(postureBundles),
                [new PlanRevisionEntry(0, triggerReason, draftPlan.CreatedAt)]);

            _plans[draftPlan.PlanId] = rec;
            foreach (PlanPickDto pick in draftPlan.Picks)
            {
                _pickToPlan[pick.PickId] = draftPlan.PlanId;
            }
        }

        return Task.FromResult(Result<StrategyPlanDto>.Success(draftPlan));
    }

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto>> ApproveDraftAsync(
        PlanId planId,
        PlanPosture chosenPosture,
        long approvedById,
        DateTimeOffset approvedAtUtc,
        long liveAvailableCashMinor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (approvedById <= 0)
        {
            return Task.FromResult(Result<StrategyPlanDto>.Failure(
                DomainError.Validation("plan.approval_required", "Explicit user approval is required to activate a plan.")));
        }

        lock (_gate)
        {
            if (!_plans.TryGetValue(planId, out StoredPlanRecord? rec))
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.NotFound("plan.not_found", "The requested goal plan could not be found.")));
            }

            if (rec.Plan.Status != PlanStatus.DraftRecommendation)
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.Conflict("plan.not_draft", "Only draft recommendations can be approved.")));
            }

            SolvedPostureBundle chosenBundle = rec.PostureBundles.TryGetValue(chosenPosture, out SolvedPostureBundle? found)
                ? found
                : rec.PostureBundles[rec.Plan.ChosenPosture];

            if (chosenBundle.TotalAllocated.AmountMinor > liveAvailableCashMinor)
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.Conflict(
                        "plan.exceeds_live_cash",
                        "Available Cash has changed and can no longer cover this plan without touching Protected Reserve. Rebuild the plan first.")));
            }

            // Supersede any existing active plan for the same Strategy (enforces 1 active plan per Strategy).
            foreach (StoredPlanRecord other in _plans.Values)
            {
                if (other.Plan.StrategyId == rec.Plan.StrategyId &&
                    other.Plan.PlanId != planId &&
                    other.Plan.Status == PlanStatus.Active)
                {
                    other.Plan = other.Plan with
                    {
                        Status = PlanStatus.Superseded,
                        UpdatedAt = approvedAtUtc,
                    };
                }
            }

            // Re-index pick lookups if posture switched picks
            foreach (PlanPickDto oldPick in rec.Plan.Picks)
            {
                _pickToPlan.Remove(oldPick.PickId);
            }

            foreach (PlanPickDto newPick in chosenBundle.Picks)
            {
                _pickToPlan[newPick.PickId] = planId;
            }

            int nextRevision = rec.Plan.RevisionCount + 1;
            rec.Revisions.Add(new PlanRevisionEntry(nextRevision, $"Approved under {chosenPosture.ToDisplayLabel()}", approvedAtUtc));

            rec.Plan = rec.Plan with
            {
                Status = PlanStatus.Active,
                ChosenPosture = chosenPosture,
                AvailableCashSnapshot = new Money(liveAvailableCashMinor, rec.Plan.Currency),
                TotalAllocated = chosenBundle.TotalAllocated,
                ExpectedGainLow = chosenBundle.Comparison.ExpectedGainLow,
                ExpectedGainHigh = chosenBundle.Comparison.ExpectedGainHigh,
                GoalPaceStatus = chosenBundle.GoalPaceStatus,
                GoalPaceSummary = chosenBundle.GoalPaceSummary,
                Picks = chosenBundle.Picks,
                RevisionCount = nextRevision,
                ApprovedById = approvedById,
                ApprovedAt = approvedAtUtc,
                UpdatedAt = approvedAtUtc,
            };

            return Task.FromResult(Result<StrategyPlanDto>.Success(rec.Plan));
        }
    }

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto?>> GetActiveByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            StrategyPlanDto? active = _plans.Values
                .Select(r => r.Plan)
                .FirstOrDefault(p => p.StrategyId == strategyId && p.Status == PlanStatus.Active);

            return Task.FromResult(Result<StrategyPlanDto?>.Success(active));
        }
    }

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto?>> GetLatestDraftByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            StrategyPlanDto? draft = _plans.Values
                .Select(r => r.Plan)
                .Where(p => p.StrategyId == strategyId && p.Status == PlanStatus.DraftRecommendation)
                .OrderByDescending(p => p.CreatedAt)
                .FirstOrDefault();

            return Task.FromResult(Result<StrategyPlanDto?>.Success(draft));
        }
    }

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto>> GetByIdAsync(
        PlanId planId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return _plans.TryGetValue(planId, out StoredPlanRecord? rec)
                ? Task.FromResult(Result<StrategyPlanDto>.Success(rec.Plan))
                : Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.NotFound("plan.not_found", "The requested goal plan could not be found.")));
        }
    }

    /// <inheritdoc />
    public Task<Result<PlanPickDto>> MarkPickEnteredAsync(
        PlanPickId pickId,
        Money investedAmount,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (investedAmount.AmountMinor <= 0)
        {
            return Task.FromResult(Result<PlanPickDto>.Failure(
                DomainError.Validation("plan.invalid_amount", "Invested trade amount must be positive.")));
        }

        lock (_gate)
        {
            if (!_pickToPlan.TryGetValue(pickId, out PlanId planId) ||
                !_plans.TryGetValue(planId, out StoredPlanRecord? rec))
            {
                return Task.FromResult(Result<PlanPickDto>.Failure(
                    DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found.")));
            }

            if (rec.Plan.Status != PlanStatus.Active)
            {
                return Task.FromResult(Result<PlanPickDto>.Failure(
                    DomainError.Conflict(
                        "plan.approval_required",
                        "You must approve and start this Goal Plan before entering trades against its picks.")));
            }

            List<PlanPickDto> picks = [.. rec.Plan.Picks];
            int idx = picks.FindIndex(p => p.PickId == pickId);
            if (idx < 0)
            {
                return Task.FromResult(Result<PlanPickDto>.Failure(
                    DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found.")));
            }

            PlanPickDto pick = picks[idx];
            if (pick.Status == PlanPickStatus.Skipped || pick.Status == PlanPickStatus.Settled)
            {
                return Task.FromResult(Result<PlanPickDto>.Failure(
                    DomainError.Conflict("plan.pick_closed", "This pick is already skipped or settled.")));
            }

            if (investedAmount.Currency != pick.RemainingEnvelope.Currency)
            {
                return Task.FromResult(Result<PlanPickDto>.Failure(
                    DomainError.Validation("plan.currency_mismatch", "Trade currency must match the plan currency.")));
            }

            if (investedAmount.AmountMinor > pick.RemainingEnvelope.AmountMinor)
            {
                return Task.FromResult(Result<PlanPickDto>.Failure(
                    DomainError.Validation(
                        "plan.envelope_exceeded",
                        $"Trade cost ({investedAmount.FormatPlain()}) exceeds this pick's remaining budget envelope ({pick.RemainingEnvelope.FormatPlain()}).")));
            }

            PlanPickDto updatedPick = pick with
            {
                RemainingEnvelope = new Money(pick.RemainingEnvelope.AmountMinor - investedAmount.AmountMinor, pick.RemainingEnvelope.Currency),
                Status = PlanPickStatus.Entered,
            };

            picks[idx] = updatedPick;
            rec.Plan = rec.Plan with { Picks = picks, UpdatedAt = updatedAtUtc };

            return Task.FromResult(Result<PlanPickDto>.Success(updatedPick));
        }
    }

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto>> ReleaseSkippedPickAsync(
        PlanPickId pickId,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_pickToPlan.TryGetValue(pickId, out PlanId planId) ||
                !_plans.TryGetValue(planId, out StoredPlanRecord? rec))
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found.")));
            }

            if (rec.Plan.Status != PlanStatus.Active)
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.Conflict("plan.approval_required", "Only picks on an active plan can be skipped.")));
            }

            List<PlanPickDto> picks = [.. rec.Plan.Picks];
            int idx = picks.FindIndex(p => p.PickId == pickId);
            if (idx < 0)
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found.")));
            }

            PlanPickDto pick = picks[idx];
            if (pick.Status != PlanPickStatus.PendingPlaybook)
            {
                return Task.FromResult(Result<StrategyPlanDto>.Failure(
                    DomainError.Conflict("plan.pick_not_pending", "Only pending picks can be skipped.")));
            }

            long releasedMinor = pick.RemainingEnvelope.AmountMinor;
            picks[idx] = pick with
            {
                RemainingEnvelope = Money.Zero(pick.RemainingEnvelope.Currency),
                Status = PlanPickStatus.Skipped,
            };

            long newTotalAllocated = Math.Max(0L, rec.Plan.TotalAllocated.AmountMinor - releasedMinor);
            int nextRev = rec.Plan.RevisionCount + 1;
            rec.Revisions.Add(new PlanRevisionEntry(nextRev, $"Skipped {pick.EventTicker} and released budget", updatedAtUtc));

            rec.Plan = rec.Plan with
            {
                Picks = picks,
                TotalAllocated = new Money(newTotalAllocated, rec.Plan.Currency),
                RevisionCount = nextRev,
                UpdatedAt = updatedAtUtc,
            };

            return Task.FromResult(Result<StrategyPlanDto>.Success(rec.Plan));
        }
    }

    private static Result ValidatePickUniqueness(IReadOnlyList<PlanPickDto> picks)
    {
        HashSet<MarketEventId> ids = [];
        HashSet<string> tickers = new(StringComparer.OrdinalIgnoreCase);

        foreach (PlanPickDto pick in picks)
        {
            if (!ids.Add(pick.MarketEventId) || !tickers.Add(pick.NormalizedEventTicker))
            {
                return Result.Failure(
                    DomainError.Conflict("plan.duplicate_pick", "A plan cannot recommend the same market event twice."));
            }
        }

        return Result.Success();
    }

    private sealed class StoredPlanRecord(
        StrategyPlanDto plan,
        Dictionary<PlanPosture, SolvedPostureBundle> postureBundles,
        List<PlanRevisionEntry> revisions)
    {
        public StrategyPlanDto Plan { get; set; } = plan;

        public Dictionary<PlanPosture, SolvedPostureBundle> PostureBundles { get; } = postureBundles;

        public List<PlanRevisionEntry> Revisions { get; } = revisions;
    }

    private sealed record PlanRevisionEntry(int RevisionNumber, string TriggerReason, DateTimeOffset CreatedAt);
}
