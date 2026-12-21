/// @file optimization.hpp
/// @brief Box-constrained Strong-Wolfe `L-BFGS-B` (§6.3), Brent shared-budget
/// Lagrangian dual solver with KKT complementary slackness certificate (§6.4),
/// Mak-Morton-Wood SAA MRP paired CRN optimality gap (§6.5), and Owen-scrambled
/// Sobol Jansen total-effect sensitivity indices (§6.5).
///
/// @details
/// Subsystem Role:
///   Implements Phase 4 (§6.3–§6.5) of `docs/FINAL_FORM.md` and satisfies
///   `proofs/TEST_MAP.md` rows B1, D1–D3, and M1–M3.
///
/// Arena Lifetime Contract:
///   Every optimizer operates strictly inside caller-owned spans and a
///   pass-by-value `ScratchArena`. Zero dynamic heap allocations occur.
#pragma once

#include "gravity/plan_core.hpp"
#include "gravity/qmc.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace gravity::plan {

// ============================================================================
// 1. Box-Constrained Strong-Wolfe L-BFGS-B (§6.3, TEST_MAP B1)
// ============================================================================

/// @brief Callback signature evaluating `f(x)` and writing gradient `grad[0..n-1]`.
/// Returns `PlanErrorCode::NonFiniteInput` if `f(x)` or any gradient coordinate is non-finite.
using ObjectiveGradFn = FunctionRef<PlanResult<Real>(std::span<const Real> x, std::span<Real> grad) noexcept>;

/// @brief Configuration for box-constrained `L-BFGS-B`.
struct LbfgsbConfig {
    /// @brief Number of `(s_k, y_k)` curvature pairs retained (typically 5..10).
    std::uint32_t history_size = 7;
    /// @brief Maximum outer quasi-Newton iterations.
    std::uint32_t max_iterations = 200;
    /// @brief Projected-gradient infinity-norm stopping tolerance.
    Real grad_tol = 1e-8;
    /// @brief Armijo sufficient-decrease constant $c_1 \in (0, 1)$.
    Real c1 = 1e-4;
    /// @brief Curvature constant $c_2 \in (c_1, 1)$.
    Real c2 = 0.9;
};

/// @brief Convergence diagnostics returned by `minimize_lbfgsb`.
struct LbfgsbResult {
    /// @brief Optimal objective value $f(x^*)$.
    Real f_val = 0.0;
    /// @brief Final infinity norm of the box-projected gradient $\|\text{pg}\|_\infty$.
    Real proj_grad_inf = 0.0;
    /// @brief Iterations completed.
    std::uint32_t iterations = 0;
    /// @brief True iff $\|\text{pg}\|_\infty \le \text{grad\_tol}$.
    bool converged = false;
};

/// @brief Minimizes a smooth objective $f(x)$ over the box $[l, u]$ via projected
/// two-loop L-BFGS with curvature-skip guard and Strong-Wolfe backtracking.
///
/// @details
/// Guarantees box invariance ($l \le x_k \le u$) at every single iterate and
/// traps non-finite objective/gradient outputs with `PlanErrorCode::NonFiniteInput`.
[[nodiscard]] PlanResult<LbfgsbResult> minimize_lbfgsb(
    ObjectiveGradFn eval_fn,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<Real> x_inout,
    const LbfgsbConfig& cfg,
    ScratchArena scratch) noexcept;

// ============================================================================
// 2. Shared-Budget Lagrangian Dual Solver (Brent's Method, §6.4, D1–D3)
// ============================================================================

/// @brief Primal subproblem callback: given dual price $\lambda \ge 0$, writes
/// the optimal allocation $x^*(\lambda) \in [l, u]$ into `x_out`.
using PrimalOracleFn = FunctionRef<PlanResult<void>(Real lambda, std::span<Real> x_out) noexcept>;

/// @brief KKT certificate returned by `solve_shared_budget_dual`.
struct DualBudgetCertificate {
    /// @brief Optimal shadow price $\lambda^* \ge 0$ (0 when budget is slack).
    Real lambda_star = 0.0;
    /// @brief Final spend $c \cdot x^*(\lambda^*)$.
    Real total_spend = 0.0;
    /// @brief Residual $c \cdot x^*(\lambda^*) - B$ ($\le 0$ at feasibility).
    Real budget_residual = 0.0;
    /// @brief KKT complementary slackness residual $|\lambda^* \cdot (c\cdot x^* - B)|$.
    Real kkt_slackness_residual = 0.0;
    /// @brief Number of primal oracle evaluations.
    std::uint32_t evals = 0;
    /// @brief True iff the budget constraint bound tightly ($\lambda^* > 0$).
    bool budget_bound = false;
};

/// @brief Finds the optimal shared-budget dual multiplier $\lambda^* \ge 0$ such
/// that $c \cdot x^*(\lambda^*) \le B$ and $\lambda^* (c\cdot x^*(\lambda^*) - B) = 0$
/// using Brent's root-finder on the monotone dual residual $\phi(\lambda)$.
[[nodiscard]] PlanResult<DualBudgetCertificate> solve_shared_budget_dual(
    PrimalOracleFn primal_oracle,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x,
    Real tol = 1e-10,
    std::uint32_t max_evals = 100) noexcept;

// ============================================================================
// 3. Mak-Morton-Wood SAA MRP Paired CRN Gap (§6.5, TEST_MAP M1)
// ============================================================================

/// @brief Scenario-level objective callback evaluating `f(x, scenario_u)` for a
/// candidate `x` under a fixed scenario draw `scenario_u`.
using ScenarioObjectiveFn = FunctionRef<Real(std::span<const Real> x, Real scenario_u) noexcept>;

/// @brief Result of Mak-Morton-Wood Multiple Replications Procedure (MRP) paired
/// Common Random Numbers (CRN) optimality-gap estimation.
struct MrpGapResult {
    /// @brief Mean optimality gap across replications ($\ge 0$).
    Real mean_gap = 0.0;
    /// @brief Sample variance of replication gaps.
    Real var_gap = 0.0;
    /// @brief Minimum single-replication gap observed (must be $\ge -\varepsilon$ under CRN).
    Real min_gap = 0.0;
    /// @brief Number of independent CRN replications evaluated.
    std::uint32_t num_replications = 0;
};

/// @brief Estimates the SAA optimality gap of candidate `x_hat` against a
/// per-replication empirical minimizer `solve_sample_opt` using shared CRN
/// scenarios (M1: every paired replication gap is guaranteed $\ge 0$).
[[nodiscard]] PlanResult<MrpGapResult> eval_mrp_paired_gap(
    std::span<const Real> x_hat,
    ScenarioObjectiveFn scenario_obj,
    FunctionRef<void(std::span<const Real> scenarios, std::span<Real> x_opt) noexcept> solve_sample_opt,
    std::uint32_t num_replications,
    std::uint32_t samples_per_rep,
    std::uint64_t seed,
    ScratchArena scratch) noexcept;

// ============================================================================
// 4. Jansen Sobol Total-Effect Sensitivity Indices (§6.5, TEST_MAP M2–M3)
// ============================================================================

/// @brief Scalar model evaluation callback taking a `d`-dimensional parameter
/// vector `u in [0, 1]^d` and returning scalar output `Y(u)`.
using ScalarModelFn = FunctionRef<Real(std::span<const Real> u) noexcept>;

/// @brief Computes first-order ($S_i$) and Jansen total-effect ($S_{T_i}$) Sobol
/// sensitivity indices using $2^{\text{log2\_n}}$ Owen-scrambled Joe-Kuo Sobol
/// points (`A` and `B` matrices drawn from a $2d$-dimensional Sobol sequence).
///
/// @details
/// Jansen estimator:
/// $$S_{T_i} = \frac{\frac{1}{2N}\sum_{m=1}^N (f(A_m) - f(A_B^{(i)}_m))^2}{\text{Var}(f(A))}$$
[[nodiscard]] PlanResult<void> compute_sobol_jansen_indices(
    ScalarModelFn model,
    std::size_t dim,
    std::uint32_t log2_samples,
    std::uint64_t seed,
    std::span<Real> out_first_order,
    std::span<Real> out_total_effect,
    ScratchArena scratch) noexcept;

}  // namespace gravity::plan
