/// @file resource.hpp
/// @brief Bidirectional resource allocation projections (§6.1), Stochastic
/// Frontier Analysis (JLMS + Battese-Coelli with sign-split `erfcx` & 5-term
/// asymptotic series, §6.2), log-space Cobb-Douglas & Translog production
/// frontiers with analytical gradients/Hessians, Householder-QR Gamma GLM IRLS,
/// and Duan `log1p` smearing / exact Log-Normal retransformation.
///
/// @details
/// Subsystem Role:
///   Implements Phase 4 (§6.1–§6.2) of `docs/FINAL_FORM.md` and satisfies
///   `proofs/TEST_MAP.md` rows P1–P6 and F1–F5.
///
/// Arena Lifetime Contract:
///   All routines operate on caller-owned `std::span` buffers and pass-by-value
///   `ScratchArena` memory. Zero dynamic heap allocations occur in hot paths.
///
/// IEEE 754 Invariants:
///   Compiled under `-fno-fast-math`. Naive budget scaling is intentionally
///   omitted because it violates positive lower bounds (TEST_MAP P1).
#pragma once

#include "gravity/plan_core.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace gravity::plan {

// ============================================================================
// 1. Box + Budget Feasibility Projections (§6.1, TEST_MAP P2–P6)
// ============================================================================

/// @brief Diagnostics returned by box+budget projection operators.
struct ProjectionResult {
    /// @brief Final spend $\sum_i c_i x'_i \le B$.
    Real total_spend = 0.0;
    /// @brief Dual multiplier $\tau^* \ge 0$ (Euclidean) or excess scale $\theta \in [0, 1]$ (baseline scaling).
    Real multiplier = 0.0;
    /// @brief True iff the budget constraint $c \cdot x' = B$ bound tightly.
    bool budget_bound = false;
};

/// @brief Baseline-preserving excess scaling onto $\{x : l \le x \le u,\ c \cdot x \le B\}$
/// (spec §6.1, TEST_MAP P2, P3, P6).
///
/// @details
/// First clamps `x_raw` into `[lower, upper]`. If $c \cdot x_{\text{clamped}} \le B$,
/// returns it unchanged ($\theta = 1$). Otherwise scales only the discretionary
/// excess above `lower` by $\theta = (B - c\cdot l) / (c\cdot x_{\text{clamped}} - c\cdot l) \in [0, 1]$,
/// guaranteeing $l_i \le x'_i \le x_i$ and exact spend $c\cdot x' = B$.
/// Rejects infeasible mandatory spend $c\cdot l > B$ with `PlanErrorCode::InfeasibleBudget`.
[[nodiscard]] PlanResult<ProjectionResult> project_baseline_excess_scaling(
    std::span<const Real> x_raw,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x) noexcept;

/// @brief Nearest-point Euclidean (water-filling) projection onto
/// $\{x : l \le x \le u,\ c \cdot x \le B\}$ (spec §6.1, TEST_MAP P4, P5, P6).
///
/// @details
/// Solves $\min_{l \le x \le u,\ c\cdot x \le B} \frac{1}{2}\|x - x_{\text{raw}}\|_2^2$
/// via KKT water-filling $x_i(\tau) = \text{clip}(x_{\text{raw},i} - \tau c_i, l_i, u_i)$
/// where $\phi(\tau) = c\cdot x(\tau) - B$ is continuous and strictly non-increasing
/// (verified in Lean 4 `Projection.residual_antitone`).
[[nodiscard]] PlanResult<ProjectionResult> project_euclidean_box_budget(
    std::span<const Real> x_raw,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x) noexcept;

// ============================================================================
// 2. Stochastic Frontier Analysis (SFA) — Stable Double Precision (§6.2, F1–F3)
// ============================================================================

/// @brief Scaled complementary error function $\text{erfcx}(x) = e^{x^2}\text{erfc}(x)$
/// accurate to $< 10^{-14}$ relative error across $x \in [-26, +10^6]$ with zero
/// underflow or overflow.
[[nodiscard]] Real erfcx_stable(Real x) noexcept;

/// @brief Variance and location parameters for a Normal / Half-Normal or
/// Truncated-Normal Stochastic Frontier model ($\varepsilon = v - u$).
struct SfaParams {
    /// @brief Standard deviation of symmetric noise $v \sim \mathcal{N}(0, \sigma_v^2)$ (`> 0`).
    Real sigma_v = 0.2;
    /// @brief Scale of one-sided inefficiency $u \sim \mathcal{N}^+(\mu, \sigma_u^2)$ (`> 0`).
    Real sigma_u = 0.5;
    /// @brief Pre-truncation mean $\mu$ (`0.0` for half-normal).
    Real mu = 0.0;
};

/// @brief Combined SFA conditional inefficiency (JLMS) and technical efficiency
/// (Battese-Coelli & plug-in) predictors for one composed residual $\varepsilon$.
struct SfaEfficiency {
    /// @brief JLMS conditional expected inefficiency $\mathbb{E}[u \mid \varepsilon] \ge 0$.
    Real jlms = 0.0;
    /// @brief Plug-in efficiency $\exp(-\text{JLMS}) \in (0, 1]$.
    Real plugin_te = 1.0;
    /// @brief Battese-Coelli technical efficiency $\mathbb{E}[\exp(-u) \mid \varepsilon] \in (0, 1]$.
    /// Satisfies Jensen's inequality `battese_coelli >= plugin_te`.
    Real battese_coelli = 1.0;
};

/// @brief Evaluates stable binary64 JLMS and Battese-Coelli SFA efficiency terms
/// using the exact sign-split `erfcx` formulation and 5-term asymptotic series
/// at $z \le -40$ verified in `proofs/oracle/sfa.py` (TEST_MAP F1–F3).
[[nodiscard]] PlanResult<SfaEfficiency> eval_sfa_efficiency(
    const SfaParams& params,
    Real eps) noexcept;

// ============================================================================
// 3. Log-Space Cobb-Douglas & Translog Production Frontiers (§6.2, TEST_MAP F4)
// ============================================================================

/// @brief Parameters for a Cobb-Douglas production frontier
/// $Y(x) = \exp(\beta_0 + \sum_i \beta_i \ln x_i)$ with $x_i > 0$.
struct CobbDouglasModel {
    /// @brief Log-TFP intercept $\beta_0$.
    Real beta0 = 0.0;
    /// @brief Output elasticities $\beta_i$ (length `d`).
    std::span<const Real> beta;
};

/// @brief Parameters for a Translog production frontier
/// $\ln Y(x) = \beta_0 + \sum_i \beta_i \ln x_i + \frac{1}{2} \sum_{i,j} \gamma_{ij} \ln x_i \ln x_j$.
struct TranslogModel {
    /// @brief Log-TFP intercept $\beta_0$.
    Real beta0 = 0.0;
    /// @brief First-order log-input elasticities $\beta_i$ (length `d`).
    std::span<const Real> beta;
    /// @brief Symmetric row-major second-order interaction matrix $\gamma_{ij}$ (length `d * d`).
    std::span<const Real> gamma;
};

/// @brief Evaluates Cobb-Douglas output $Y(x)$, analytical gradient $\nabla Y(x)$
/// (length `d`, optional), and analytical Hessian $\nabla^2 Y(x)$ (row-major
/// `d * d`, optional) for strictly positive inputs `x_i > 0`.
[[nodiscard]] PlanResult<Real> eval_cobb_douglas(
    const CobbDouglasModel& model,
    std::span<const Real> x,
    std::span<Real> out_grad,
    std::span<Real> out_hess) noexcept;

/// @brief Evaluates Translog output $Y(x)$, analytical gradient $\nabla Y(x)$
/// (length `d`, optional), and analytical Hessian $\nabla^2 Y(x)$ (row-major
/// `d * d`, optional) for strictly positive inputs `x_i > 0`.
[[nodiscard]] PlanResult<Real> eval_translog(
    const TranslogModel& model,
    std::span<const Real> x,
    std::span<Real> out_grad,
    std::span<Real> out_hess) noexcept;

// ============================================================================
// 4. Householder-QR Gamma GLM IRLS & Retransformation Estimators (§6.2, F5)
// ============================================================================

/// @brief Result diagnostics from a Gamma GLM (log-link) IRLS fit via Householder QR.
struct GammaGlmFitResult {
    /// @brief Number of IRLS iterations executed.
    std::uint32_t iterations = 0;
    /// @brief Final scaled deviance / convergence step norm.
    Real max_delta = 0.0;
    /// @brief True iff IRLS converged within tolerance.
    bool converged = false;
};

/// @brief Fits a log-link Gamma GLM ($\mathbb{E}[y_i] = \exp(X_i \beta)$) via
/// Iteratively Reweighted Least Squares (IRLS) solved with Householder QR
/// decomposition (zero normal-equation squaring of condition numbers).
///
/// @details
/// Rejects rank-deficient design matrices with
/// `PlanErrorCode::SingularOrRankDeficientMatrix` (TEST_MAP F5).
[[nodiscard]] PlanResult<GammaGlmFitResult> fit_gamma_glm_irls_qr(
    std::span<const Real> x_row_major,
    std::size_t n_rows,
    std::size_t n_cols,
    std::span<const Real> y,
    std::span<Real> out_beta,
    ScratchArena scratch,
    std::uint32_t max_iter = 50,
    Real tol = 1e-10) noexcept;

/// @brief Computes Duan's non-parametric smearing factor $\frac{1}{n}\sum_i \exp(r_i)$
/// using `std::expm1` / `log1p` stability for retransforming log-scale models.
[[nodiscard]] PlanResult<Real> duan_smearing_factor(
    std::span<const Real> log_residuals) noexcept;

/// @brief Exact Log-Normal retransformation $\exp(\mu + \frac{1}{2}\sigma^2)$
/// for homoscedastic Gaussian log-scale residuals.
[[nodiscard]] PlanResult<Real> lognormal_retransform(Real log_mu, Real sigma_sq) noexcept;

}  // namespace gravity::plan
