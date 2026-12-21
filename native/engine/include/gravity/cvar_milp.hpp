/// @file cvar_milp.hpp
/// @brief Rockafellar-Uryasev (2000, 2002) Mixed-Integer Linear CVaR_alpha
/// optimization, EVPI fast-reject gating, Sobol/CRN normal scenario generation,
/// and comparative posture ranking for the Edgemont Universal Planning Engine.
///
/// @details
/// Mathematical Formulation:
///   Given decision vector $x \in \mathbb{R}^n$ with mixed Continuous / Integer /
///   Binary domains, linear expected utility $c^T x$, $S$ discrete scenario loss
///   rows $L_s(x) = L_s^T x + d_s$ with probabilities $p_s$ ($\sum p_s = 1$),
///   confidence level $\alpha \in (0, 1)$, and risk aversion $\lambda \ge 0$:
///
///   $$\max_{x, \zeta, z \ge 0} \; c^T x - \lambda \left(\zeta + \frac{1}{1-\alpha} \sum_{s=1}^S p_s z_s\right)$$
///   subject to:
///     - $L_s^T x - \zeta - z_s \le -d_s$ for all $s = 0 \dots S-1$
///     - $A_{\text{ineq}} x \le b_{\text{ineq}}$
///     - Optional hard tail-risk cap: $\zeta + \frac{1}{1-\alpha} \sum_s p_s z_s \le \tau_{\max}$
///     - Box bounds $l_i \le x_i \le u_i$ and integrality ($x_i \in \mathbb{Z}$ or $\{0, 1\}$)
///
///   Solved via deterministic Two-Phase Simplex LP relaxations inside a best-first
///   Branch-and-Bound tree, followed by an independent post-solve hard-feasibility
///   audit (never blindly trusting LP/MILP status codes).
///
/// Thread-Safety Guarantees:
///   All functions are stateless and re-entrant across concurrent threads operating
///   on disjoint input/output buffers.
#pragma once

#include "gravity/plan_core.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace gravity::plan {

/// @brief Decision variable domain kind for CVaR MILP optimization.
enum class CvarVarKind : std::uint8_t {
    Continuous = 0,
    Integer = 1,
    Binary = 2,
};

/// @brief Non-owning view of a Rockafellar-Uryasev CVaR_alpha MILP instance.
struct CvarMilpProblemView {
    std::size_t num_vars = 0;
    std::span<const Real> expected_utility_coeffs{};
    std::span<const Real> lower_bounds{};
    std::span<const Real> upper_bounds{};
    std::span<const CvarVarKind> var_kinds{};

    std::size_t num_scenarios = 0;
    /// @brief Row-major `num_scenarios x num_vars` scenario loss coefficients.
    std::span<const Real> scenario_losses_row_major{};
    /// @brief Optional length `num_scenarios` constant loss offsets (empty = all 0).
    std::span<const Real> scenario_offsets{};
    /// @brief Optional length `num_scenarios` probabilities summing to 1 (empty = uniform).
    std::span<const Real> scenario_probs{};

    Real alpha = 0.90;
    Real risk_aversion = 0.25;
    bool has_cvar_cap = false;
    Real cvar_cap = 0.0;

    std::size_t num_inequalities = 0;
    /// @brief Row-major `num_inequalities x num_vars` inequality matrix (`A x <= b`).
    std::span<const Real> ineq_coeffs_row_major{};
    /// @brief Length `num_inequalities` right-hand side vector `b`.
    std::span<const Real> ineq_rhs{};

    /// @brief Maximum Branch-and-Bound nodes explored (0 uses default 4096).
    std::uint32_t max_bb_nodes = 4096;
};

/// @brief Independently audited CVaR MILP solution summary.
struct CvarMilpSummary {
    Real expected_utility = 0.0;
    Real var_alpha = 0.0;
    Real cvar_alpha = 0.0;
    Real risk_adjusted_objective = 0.0;
    std::uint32_t nodes_explored = 0;
    bool is_optimal = false;
};

/// @brief Solves a Rockafellar-Uryasev CVaR_alpha MILP via Two-Phase Simplex +
/// best-first Branch-and-Bound and independently audits hard feasibility.
[[nodiscard]] PlanResult<CvarMilpSummary> solve_cvar_milp(
    const CvarMilpProblemView& problem,
    std::span<Real> out_x) noexcept;

/// @brief Result of the fast Expected Value of Perfect Information (EVPI) gate.
struct EvpiGateReport {
    Real evpi = 0.0;
    Real expected_value_with_perfect_info = 0.0;
    Real expected_value_without_info = 0.0;
    std::uint32_t best_prior_alternative = 0;
    bool proceed_to_evsi = false;
};

/// @brief Evaluates empirical EVPI from `num_alternatives x num_scenarios`
/// synchronized utility draws (row-major) and gates `proposed_info_cost`.
[[nodiscard]] PlanResult<EvpiGateReport> eval_evpi_gate(
    std::span<const Real> utilities_row_major,
    std::size_t num_alternatives,
    std::size_t num_scenarios,
    Real proposed_info_cost) noexcept;

/// @brief Generates a row-major `num_samples x num_dims` matrix of standard-normal
/// draws using Owen-scrambled Joe-Kuo Sobol sequences + Acklam inverse normal CDF.
[[nodiscard]] PlanResult<void> generate_sobol_normals(
    std::size_t num_samples,
    std::size_t num_dims,
    std::uint64_t seed,
    std::span<Real> out_normals_row_major) noexcept;

/// @brief Candidate posture metrics for comparative ranking (`K >= 1`).
struct PostureCandidate {
    std::uint64_t candidate_id = 0;
    Real expected_gain = 0.0;
    Real stress_downside = 0.0;
    Real diversification_score = 0.0;
    bool feasible = false;
};

/// @brief Ranked posture output produced by `rank_postures`.
struct RankedPosture {
    std::uint64_t candidate_id = 0;
    Real composite_score = 0.0;
    std::uint32_t rank = 0;
    bool feasible = false;
};

/// @brief Comparatively ranks candidate postures while enforcing the hard-constraint
/// firewall (infeasible candidates are strictly segregated below feasible ones).
[[nodiscard]] PlanResult<std::uint32_t> rank_postures(
    std::span<const PostureCandidate> candidates,
    Real weight_gain,
    Real weight_downside,
    Real weight_diversification,
    std::span<RankedPosture> out_ranked) noexcept;

}  // namespace gravity::plan
