/// @file risk_mpc.hpp
/// @brief Coherent risk (`CVaR` via Rockafellar-Uryasev, §7.2), Multi-Objective
/// selectors (Pareto dominance, Lexicographic tiers, Augmented Chebyshev $L_\infty$,
/// Keeney-Raiffa multiplicative utility, §7.1), Value of Information (`EVPI`/`EVSI`,
/// §4.4), `PredDiagnostics` credibility gates (`CRPS`, Brier, Log Score, $\hat{R}$,
/// ESS, PSIS $\hat{k}$), sequential `CUSUM` / `Page-Hinkley` drift triggers, and
/// receding-horizon Adaptive MPC (§9.3, §3.3).
///
/// @details
/// Subsystem Role:
///   Implements Phase 5 of `docs/FINAL_FORM.md` and satisfies `proofs/TEST_MAP.md`
///   rows U1–U3, C1–C2, V1, and A1.
///
/// Arena Lifetime Contract:
///   All routines operate strictly on caller-owned spans and pass-by-value
///   `ScratchArena` memory. Zero dynamic heap allocations occur in hot paths.
#pragma once

#include "gravity/plan_core.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace gravity::plan {

// ============================================================================
// 1. Coherent Tail Risk: Rockafellar-Uryasev CVaR & VaR (§7.2, C1–C2)
// ============================================================================

/// @brief Coherent tail-risk summary for a finite scenario loss distribution.
struct RiskSummary {
    /// @brief Confidence level $\alpha \in (0, 1)$ (e.g. 0.90 or 0.95).
    Real alpha = 0.95;
    /// @brief Value-at-Risk $\text{VaR}_\alpha$ (Rockafellar-Uryasev minimizer $\eta^*$).
    Real var = 0.0;
    /// @brief Conditional Value-at-Risk $\text{CVaR}_\alpha = \min_\eta \left\{\eta + \frac{1}{1-\alpha}\mathbb{E}[(L-\eta)_+]\right\}$.
    Real cvar = 0.0;
    /// @brief Expected loss $\mathbb{E}[L]$.
    Real mean_loss = 0.0;
};

/// @brief Evaluates the Rockafellar-Uryasev objective
/// $F_\alpha(\eta) = \eta + \frac{1}{1-\alpha} \sum_s p_s \max(L_s - \eta, 0)$
/// at a given threshold $\eta$ (uniform weights when `probs` is empty).
[[nodiscard]] PlanResult<Real> eval_rockafellar_uryasev_objective(
    std::span<const Real> losses,
    std::span<const Real> probs,
    Real alpha,
    Real eta) noexcept;

/// @brief Computes exact finite-scenario $\text{VaR}_\alpha$ and coherent
/// $\text{CVaR}_\alpha$ via the Rockafellar-Uryasev formulation (TEST_MAP C1–C2).
[[nodiscard]] PlanResult<RiskSummary> eval_var_cvar(
    std::span<const Real> losses,
    std::span<const Real> probs,
    Real alpha,
    ScratchArena scratch) noexcept;

// ============================================================================
// 2. Multi-Objective Selectors: Pareto, Lexicographic, Chebyshev, Keeney-Raiffa
// ============================================================================

/// @brief Returns true iff objective vector `a` strictly Pareto-dominates `b`
/// (minimization: `a[j] <= b[j]` for all `j` and `a[j] < b[j]` for at least one `j`).
/// Strict partial order: irreflexive and transitive (TEST_MAP U1).
[[nodiscard]] bool pareto_dominates_min(
    std::span<const Real> a,
    std::span<const Real> b,
    Real tol = 1e-12) noexcept;

/// @brief Filters `num_candidates` objective rows (row-major `num_candidates x num_obj`,
/// minimization) and sets `out_is_nondominated[i] = 1` iff candidate `i` lies on the
/// strict Pareto frontier (TEST_MAP U1).
[[nodiscard]] PlanResult<std::uint32_t> filter_pareto_nondominated(
    std::span<const Real> objectives_row_major,
    std::size_t num_candidates,
    std::size_t num_objectives,
    std::span<std::uint8_t> out_is_nondominated) noexcept;

/// @brief Evaluates Augmented Chebyshev ($L_\infty$) scalarization for minimization:
/// $\max_j w_j (f_j - z_j^*) + \rho \sum_j w_j (f_j - z_j^*)$, capable of selecting
/// solutions in non-convex regions of the Pareto frontier.
[[nodiscard]] PlanResult<Real> eval_augmented_chebyshev(
    std::span<const Real> objectives,
    std::span<const Real> utopia,
    std::span<const Real> weights,
    Real rho = 1e-4) noexcept;

/// @brief Solves the Keeney-Raiffa multiplicative scaling equation
/// $1 + K = \prod_{i=1}^n (1 + K k_i)$ for the unique root $K > -1$ (TEST_MAP U2).
///
/// @details
/// - Returns `K = 0` when $|\sum k_i - 1| \le 10^{-12}$ or $n < 2$.
/// - Returns unique $K \in (-1, 0)$ when $\sum k_i > 1$ (substitutes).
/// - Returns unique $K > 0$ when $\sum k_i < 1$ and $n \ge 2$ (complements).
[[nodiscard]] PlanResult<Real> solve_keeney_raiffa_k(std::span<const Real> k_weights) noexcept;

/// @brief Evaluates normalized Keeney-Raiffa multi-attribute utility $U(u) \in [0, 1]$
/// satisfying $U(0) = 0$ and $U(1) = 1$ (TEST_MAP U3).
[[nodiscard]] PlanResult<Real> eval_keeney_raiffa_utility(
    std::span<const Real> k_weights,
    Real k_scale,
    std::span<const Real> single_attr_utils) noexcept;

// ============================================================================
// 3. Value of Information: EVPI & EVSI (§4.4, TEST_MAP V1)
// ============================================================================

/// @brief Value of Information diagnostics for a discrete decision problem.
struct VoiResult {
    /// @brief Optimal expected payoff under prior uncertainty.
    Real prior_value = 0.0;
    /// @brief Expected payoff with perfect state information.
    Real perfect_info_value = 0.0;
    /// @brief Expected payoff with noisy signal information.
    Real sample_info_value = 0.0;
    /// @brief Expected Value of Perfect Information (`>= 0`).
    Real evpi = 0.0;
    /// @brief Expected Value of Sample Information (`0 <= evsi <= evpi`).
    Real evsi = 0.0;
};

/// @brief Computes `EVPI` and `EVSI` for a discrete decision tree with `num_actions`
/// actions, `num_states` world states, and `num_signals` noisy signal outcomes.
///
/// @param prior_probs        Prior probabilities $P(\theta_s)$ (length `S`, sums to 1).
/// @param payoffs_row_major  Payoff matrix `payoffs[a * S + s]` (length `A * S`, maximize).
/// @param likelihoods_row_major Signal likelihoods $P(z_m \mid \theta_s)$ stored as
///                           `likelihoods[s * M + m]` (length `S * M`, each row sums to 1).
[[nodiscard]] PlanResult<VoiResult> eval_voi_discrete(
    std::span<const Real> prior_probs,
    std::span<const Real> payoffs_row_major,
    std::size_t num_actions,
    std::size_t num_states,
    std::span<const Real> likelihoods_row_major,
    std::size_t num_signals) noexcept;

// ============================================================================
// 4. Simulation Credibility Gates (`PredDiagnostics` & Proper Scoring)
// ============================================================================

/// @brief Convergence and calibration diagnostics required before trusting
/// stochastic simulation outputs in downstream decisions.
struct PredDiagnostics {
    /// @brief Vehtari folded split-$\hat{R}$ (must be $\le 1.01$).
    Real split_rhat = 1.0;
    /// @brief Bulk Effective Sample Size (must be $\ge 400$).
    Real bulk_ess = 1000.0;
    /// @brief Tail Effective Sample Size (must be $\ge 400$).
    Real tail_ess = 1000.0;
    /// @brief Pareto-Smoothed Importance Sampling $\hat{k}$ (must be $\le 0.70$).
    Real psis_khat = 0.2;
    /// @brief Strictly proper Continuous Ranked Probability Score (CRPS >= 0, lower is better).
    Real crps = 0.0;
};

/// @brief Enforces mandatory `PredDiagnostics` credibility gates; returns
/// `PlanErrorCode::UnverifiedSimulationDiagnostics` if any gate fails.
[[nodiscard]] PlanResult<void> audit_pred_diagnostics(const PredDiagnostics& diag) noexcept;

/// @brief Computes the strictly proper empirical Continuous Ranked Probability
/// Score (CRPS) for an ensemble forecast `samples` against observed scalar `obs`.
[[nodiscard]] PlanResult<Real> eval_crps_empirical(
    std::span<const Real> samples,
    Real obs,
    ScratchArena scratch) noexcept;

// ============================================================================
// 5. Sequential Drift Detectors (CUSUM / Page-Hinkley) & Adaptive MPC (§9.3)
// ============================================================================

/// @brief Diagnostics emitted by sequential drift detectors (`CUSUM` / `Page-Hinkley`).
struct DriftStatus {
    /// @brief Current upper cumulative-sum statistic $g_t^+ \ge 0$.
    Real upper_stat = 0.0;
    /// @brief Current lower cumulative-sum statistic $g_t^- \ge 0$.
    Real lower_stat = 0.0;
    /// @brief 0-based observation index of first threshold breach, or `-1` if in-control.
    std::int32_t alarm_index = -1;
    /// @brief True iff sequential drift exceeded threshold `h`.
    bool alarm_triggered = false;
};

/// @brief Runs two-sided sequential CUSUM over residuals `obs[t] - target_mean`
/// with slack `k_slack` (typically $0.5\sigma$) and alarm threshold `h_threshold`
/// (typically $4\sigma\text{–}5\sigma$) to detect sustained $0.5\sigma\text{–}1.5\sigma$ creep.
[[nodiscard]] PlanResult<DriftStatus> eval_cusum_drift(
    std::span<const Real> observations,
    Real target_mean,
    Real k_slack,
    Real h_threshold) noexcept;

/// @brief Runs the Page-Hinkley sequential change-point test for upward mean shift.
[[nodiscard]] PlanResult<DriftStatus> eval_page_hinkley_drift(
    std::span<const Real> observations,
    Real delta,
    Real lambda_threshold) noexcept;

/// @brief Receding-horizon MPC step proposal: wraps the full-horizon trajectory
/// recommendation and exposes ONLY the first-step action $x_t^*$ upon explicit
/// human `ApprovedDecision` without mutating historical `PlanRevisionDag` nodes (A1).
struct MpcStepProposal {
    /// @brief First-step control action $x_t^*$ eligible for immediate commitment.
    Real first_step_action = 0.0;
    /// @brief Full-horizon planned length $H \ge 1$.
    std::uint32_t horizon_steps = 1;
    /// @brief Parent immutable revision hash this proposal branches from.
    std::uint64_t parent_revision_hash = 0;
    /// @brief Deterministic assumptions digest of the proposed revision.
    std::uint64_t proposed_assumptions_hash = 0;
};

/// @brief Commits ONLY the first-step MPC action `x_t*` after verifying an
/// explicit `ApprovedDecision<MpcStepProposal>` and appends a new immutable
/// node to `dag` without overwriting any prior baseline revision (TEST_MAP A1).
[[nodiscard]] PlanResult<ExecutedAction<Real>> commit_mpc_first_step(
    const ApprovedDecision<MpcStepProposal>& approved,
    PlanRevisionDag& dag,
    std::uint32_t trigger_code,
    std::uint64_t execution_epoch) noexcept;

}  // namespace gravity::plan
