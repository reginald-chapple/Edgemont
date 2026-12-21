/// @file resource.cpp
/// @brief Implementation of Phase 4 resource projections (§6.1), stable SFA
/// (`erfcx` sign-split + 5-term asymptotic series, §6.2), Cobb-Douglas /
/// Translog analytical derivatives, Householder-QR Gamma GLM IRLS, and Duan
/// smearing / Log-Normal retransformation.
///
/// @details
/// Zero heap allocations occur in this translation unit. All temporary matrices
/// and QR factors are allocated from the caller's pass-by-value `ScratchArena`.
#include "gravity/resource.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <numbers>

namespace gravity::plan {

namespace {

constexpr Real kSqrt2 = std::numbers::sqrt2;
constexpr Real kInvSqrtPi = std::numbers::inv_sqrtpi;
constexpr Real kSqrt2OverPi = std::numbers::sqrt2 * std::numbers::inv_sqrtpi;
constexpr Real kAsymptoticSwitch = 40.0;

/// @brief Computes $\log \Phi(w)$ accurately without underflow for all finite `w`.
[[nodiscard]] inline Real log_ndtr_stable(Real w) noexcept {
    if (w >= -5.0) {
        return std::log(0.5 * std::erfc(-w / kSqrt2));
    }
    // For w < -5: Phi(w) = 0.5 * exp(-w^2 / 2) * erfcx(-w / sqrt2).
    const Real t = -w / kSqrt2;
    return -0.5 * w * w + std::log(0.5 * erfcx_stable(t));
}

/// @brief Solves an overdetermined least-squares system `A * x = b` (`m x n`, `m >= n`)
/// in-place via Householder QR factorization. Returns `SingularOrRankDeficientMatrix`
/// if any diagonal `|R[k,k]| <= rank_tol`.
[[nodiscard]] PlanResult<void> solve_householder_qr(
    std::span<Real> a_row_major,
    std::span<Real> b,
    std::size_t m,
    std::size_t n,
    std::span<Real> out_x) noexcept {
    if (m < n || n == 0U) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::SingularOrRankDeficientMatrix,
            .context="Householder QR requires m >= n >= 1",
            .diagnostic_value=static_cast<Real>(m),
        });
    }

    Real max_diag = 0.0;
    for (std::size_t k = 0; k < n; ++k) {
        // Compute column norm from row k..m-1.
        Real norm_sq = 0.0;
        for (std::size_t i = k; i < m; ++i) {
            const Real v = a_row_major[i * n + k];
            norm_sq += v * v;
        }
        const Real norm = std::sqrt(norm_sq);
        if (!std::isfinite(norm) || norm <= 1e-13 * std::max(1.0, max_diag)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::SingularOrRankDeficientMatrix,
                .context="Design matrix is rank-deficient in Householder QR",
                .diagnostic_value=norm,
            });
        }
        if (norm > max_diag) {
            max_diag = norm;
        }

        // Choose reflection sign to avoid cancellation in v[k] = a[k,k] + sign * norm.
        const Real a_kk = a_row_major[k * n + k];
        const Real alpha = (a_kk >= 0.0) ? -norm : norm;
        const Real v0 = a_kk - alpha;
        const Real beta_denom = -alpha * v0;  // = 0.5 * ||v||^2
        if (beta_denom <= 0.0) {
            continue;
        }

        a_row_major[k * n + k] = alpha;
        // Apply reflector to remaining columns j = k+1 .. n-1.
        for (std::size_t j = k + 1U; j < n; ++j) {
            Real dot = v0 * a_row_major[k * n + j];
            for (std::size_t i = k + 1U; i < m; ++i) {
                dot += a_row_major[i * n + k] * a_row_major[i * n + j];
            }
            const Real scale = dot / beta_denom;
            a_row_major[k * n + j] -= scale * v0;
            for (std::size_t i = k + 1U; i < m; ++i) {
                a_row_major[i * n + j] -= scale * a_row_major[i * n + k];
            }
        }

        // Apply reflector to RHS vector b.
        Real dot_b = v0 * b[k];
        for (std::size_t i = k + 1U; i < m; ++i) {
            dot_b += a_row_major[i * n + k] * b[i];
        }
        const Real scale_b = dot_b / beta_denom;
        b[k] -= scale_b * v0;
        for (std::size_t i = k + 1U; i < m; ++i) {
            b[i] -= scale_b * a_row_major[i * n + k];
        }
    }

    // Back-substitution on upper-triangular R.
    for (std::size_t rev = n; rev > 0; --rev) {
        const std::size_t k = rev - 1U;
        const Real r_kk = a_row_major[k * n + k];
        if (!std::isfinite(r_kk) || std::abs(r_kk) <= 1e-13 * std::max(1.0, max_diag)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::SingularOrRankDeficientMatrix,
                .context="Near-zero diagonal in Householder QR back-substitution",
                .diagnostic_value=r_kk,
            });
        }
        Real rhs = b[k];
        for (std::size_t j = k + 1U; j < n; ++j) {
            rhs -= a_row_major[k * n + j] * out_x[j];
        }
        out_x[k] = rhs / r_kk;
    }
    return {};
}

/// @brief Validates common inputs for box+budget projection operators.
[[nodiscard]] PlanResult<Real> validate_projection_inputs(
    std::span<const Real> x_raw,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x) noexcept {
    const std::size_t n = x_raw.size();
    if (n == 0U || lower.size() != n || upper.size() != n || cost.size() != n ||
        out_x.size() < n) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="Projection input/output vectors must have equal non-zero length",
            .diagnostic_value=static_cast<Real>(n),
        });
    }
    if (!std::isfinite(budget) || budget < 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Budget must be finite and non-negative",
            .diagnostic_value=budget,
        });
    }

    Real min_spend = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        if (!std::isfinite(x_raw[i]) || !std::isfinite(lower[i]) || !std::isfinite(upper[i]) ||
            !std::isfinite(cost[i]) || lower[i] > upper[i] || cost[i] < 0.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Projection requires finite x/bounds/cost with lower <= upper and cost >= 0",
                .diagnostic_value=static_cast<Real>(i),
            });
        }
        min_spend += cost[i] * lower[i];
    }

    if (min_spend > budget + 1e-12 * std::max(1.0, budget)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::InfeasibleBudget,
            .context="Mandatory minimum spend c·l exceeds budget B",
            .diagnostic_value=min_spend - budget,
        });
    }
    return min_spend;
}

}  // namespace

// ============================================================================
// 1. Box + Budget Feasibility Projections (§6.1)
// ============================================================================

PlanResult<ProjectionResult> project_baseline_excess_scaling(
    std::span<const Real> x_raw,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x) noexcept {
    const auto min_spend_res = validate_projection_inputs(x_raw, lower, upper, cost, budget, out_x);
    if (!min_spend_res) {
        return std::unexpected(min_spend_res.error());
    }
    const Real min_spend = *min_spend_res;
    const std::size_t n = x_raw.size();

    Real clamped_spend = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        out_x[i] = std::clamp(x_raw[i], lower[i], upper[i]);
        clamped_spend += cost[i] * out_x[i];
    }

    if (clamped_spend <= budget) {
        return ProjectionResult{.total_spend=clamped_spend, .multiplier=1.0, .budget_bound=false};
    }

    const Real excess_spend = clamped_spend - min_spend;
    const Real avail_excess = std::max(0.0, budget - min_spend);
    const Real theta = (excess_spend > 0.0) ? std::clamp(avail_excess / excess_spend, 0.0, 1.0) : 0.0;

    Real final_spend = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        out_x[i] = lower[i] + theta * (out_x[i] - lower[i]);
        final_spend += cost[i] * out_x[i];
    }
    return ProjectionResult{.total_spend=final_spend, .multiplier=theta, .budget_bound=true};
}

PlanResult<ProjectionResult> project_euclidean_box_budget(
    std::span<const Real> x_raw,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x) noexcept {
    const auto min_spend_res = validate_projection_inputs(x_raw, lower, upper, cost, budget, out_x);
    if (!min_spend_res) {
        return std::unexpected(min_spend_res.error());
    }
    const std::size_t n = x_raw.size();

    auto eval_phi = [&](Real tau) noexcept -> Real {
        Real spend = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            const Real xi = std::clamp(x_raw[i] - tau * cost[i], lower[i], upper[i]);
            spend += cost[i] * xi;
        }
        return spend - budget;
    };

    const Real phi0 = eval_phi(0.0);
    if (phi0 <= 0.0) {
        Real spend = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            out_x[i] = std::clamp(x_raw[i], lower[i], upper[i]);
            spend += cost[i] * out_x[i];
        }
        return ProjectionResult{.total_spend=spend, .multiplier=0.0, .budget_bound=false};
    }

    // Exact upper bracket: tau_hi >= max_i (x_raw[i] - lower[i]) / cost[i] for cost[i] > 0
    // guarantees every coordinate hits lower[i], so phi(tau_hi) = c·l - B <= 0.
    Real tau_lo = 0.0;
    Real tau_hi = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        if (cost[i] > 0.0 && x_raw[i] > lower[i]) {
            const Real needed = (x_raw[i] - lower[i]) / cost[i];
            if (needed > tau_hi) {
                tau_hi = needed;
            }
        }
    }
    tau_hi = std::max(tau_hi * 1.000001 + 1e-12, 1e-12);

    // Monotone bisection on continuous non-increasing phi(tau) reaches full binary64 precision.
    for (int iter = 0; iter < 100; ++iter) {
        const Real mid = 0.5 * (tau_lo + tau_hi);
        const Real phi_mid = eval_phi(mid);
        if (phi_mid > 0.0) {
            tau_lo = mid;
        } else {
            tau_hi = mid;
        }
        if ((tau_hi - tau_lo) <= 1e-15 * std::max(1.0, tau_hi)) {
            break;
        }
    }

    const Real tau_star = 0.5 * (tau_lo + tau_hi);
    Real final_spend = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        out_x[i] = std::clamp(x_raw[i] - tau_star * cost[i], lower[i], upper[i]);
        final_spend += cost[i] * out_x[i];
    }
    return ProjectionResult{.total_spend=final_spend, .multiplier=tau_star, .budget_bound=true};
}

// ============================================================================
// 2. Stable Scaled Complementary Error Function & SFA (§6.2)
// ============================================================================

Real erfcx_stable(Real x) noexcept {
    if (x < 0.0) {
        // Reflection identity: erfcx(-t) = 2 * exp(t^2) - erfcx(t).
        return 2.0 * std::exp(x * x) - erfcx_stable(-x);
    }
    if (x <= 26.0) {
        // Direct formula has zero underflow/overflow for 0 <= x <= 26 (exp(676) < 1e294).
        return std::exp(x * x) * std::erfc(x);
    }
    // Laplace continued fraction for large x > 26:
    // erfcx(x) = (1 / sqrt(pi)) / (x + (1/2)/(x + (2/2)/(x + ...)))
    // Backward evaluation of 16 convergents achieves < 1e-16 relative error for x > 26.
    Real cf = 0.0;
    for (int k = 16; k >= 1; --k) {
        cf = (0.5 * static_cast<Real>(k)) / (x + cf);
    }
    return kInvSqrtPi / (x + cf);
}

PlanResult<SfaEfficiency> eval_sfa_efficiency(const SfaParams& params, Real eps) noexcept {
    if (!std::isfinite(params.sigma_v) || !std::isfinite(params.sigma_u) ||
        !std::isfinite(params.mu) || !std::isfinite(eps) ||
        params.sigma_v <= 0.0 || params.sigma_u <= 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="SFA requires finite eps and strictly positive sigma_v, sigma_u",
            .diagnostic_value=eps,
        });
    }

    const Real sv2 = params.sigma_v * params.sigma_v;
    const Real su2 = params.sigma_u * params.sigma_u;
    const Real s2 = sv2 + su2;
    const Real mu_star = (-eps * su2 + params.mu * sv2) / s2;
    const Real sigma_s = (params.sigma_u * params.sigma_v) / std::sqrt(s2);
    const Real z = mu_star / sigma_s;

    // 1. JLMS E[u | eps]: 5-term asymptotic series at z <= -40 avoids cancellation.
    Real h = 0.0;
    if (z <= -kAsymptoticSwitch) {
        const Real x = -z;
        const Real t = 1.0 / (x * x);
        h = (1.0 + t * (-2.0 + t * (10.0 + t * (-74.0 + t * 706.0)))) / x;
    } else if (z >= 37.0) {
        // For z >= 37, phi(z)/Phi(z) < 1e-298 (below binary64 normal precision).
        h = z;
    } else {
        const Real mills = kSqrt2OverPi / erfcx_stable(-z / kSqrt2);
        h = z + mills;
    }
    const Real jlms = std::max(0.0, sigma_s * h);
    const Real plugin_te = std::exp(-jlms);

    // 2. Battese-Coelli E[exp(-u) | eps]: exact sign split on z (proofs/oracle/sfa.py).
    Real bc = 1.0;
    if (z < 0.0) {
        // Every exponential cancels analytically: TE = erfcx(-(z - s)/sqrt2) / erfcx(-z/sqrt2).
        bc = erfcx_stable(-(z - sigma_s) / kSqrt2) / erfcx_stable(-z / kSqrt2);
    } else {
        const Real log_te =
            -mu_star + 0.5 * sigma_s * sigma_s + log_ndtr_stable(z - sigma_s) - log_ndtr_stable(z);
        bc = std::exp(log_te);
    }
    bc = std::clamp(bc, 0.0, 1.0);

    return SfaEfficiency{.jlms=jlms, .plugin_te=plugin_te, .battese_coelli=bc};
}

// ============================================================================
// 3. Log-Space Cobb-Douglas & Translog Production Frontiers (§6.2)
// ============================================================================

PlanResult<Real> eval_cobb_douglas(
    const CobbDouglasModel& model,
    std::span<const Real> x,
    std::span<Real> out_grad,
    std::span<Real> out_hess) noexcept {
    const std::size_t d = x.size();
    if (d == 0U || model.beta.size() != d || !std::isfinite(model.beta0)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="CobbDouglasModel beta length must match x length",
            .diagnostic_value=static_cast<Real>(d),
        });
    }

    Real log_y = model.beta0;
    for (std::size_t i = 0; i < d; ++i) {
        if (!std::isfinite(x[i]) || x[i] <= 0.0 || !std::isfinite(model.beta[i])) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Cobb-Douglas inputs x_i must be finite and strictly positive",
                .diagnostic_value=x[i],
            });
        }
        log_y += model.beta[i] * std::log(x[i]);
    }
    const Real y = std::exp(log_y);
    if (!std::isfinite(y)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Cobb-Douglas output overflowed binary64",
            .diagnostic_value=log_y,
        });
    }

    if (out_grad.size() >= d) {
        for (std::size_t i = 0; i < d; ++i) {
            out_grad[i] = y * model.beta[i] / x[i];
        }
    }
    if (!out_hess.empty() && d <= (std::numeric_limits<std::size_t>::max() / d) && out_hess.size() >= d * d) {
        for (std::size_t i = 0; i < d; ++i) {
            for (std::size_t j = 0; j < d; ++j) {
                const Real delta_ij = (i == j) ? 1.0 : 0.0;
                out_hess[i * d + j] =
                    y * (model.beta[i] * model.beta[j] - delta_ij * model.beta[i]) / (x[i] * x[j]);
            }
        }
    }
    return y;
}

PlanResult<Real> eval_translog(
    const TranslogModel& model,
    std::span<const Real> x,
    std::span<Real> out_grad,
    std::span<Real> out_hess) noexcept {
    const std::size_t d = x.size();
    if (d == 0uz || d > (std::numeric_limits<std::size_t>::max() / d) ||
        model.beta.size() != d || model.gamma.size() != d * d ||
        !std::isfinite(model.beta0)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="TranslogModel dimensions must match x length",
            .diagnostic_value=static_cast<Real>(d),
        });
    }

    // Evaluate log(Y) = beta0 + sum_i beta_i ln(x_i) + 0.5 * sum_{i,j} gamma_ij ln(x_i) ln(x_j).
    Real log_y = model.beta0;
    for (std::size_t i = 0; i < d; ++i) {
        if (!std::isfinite(x[i]) || x[i] <= 0.0 || !std::isfinite(model.beta[i])) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Translog inputs x_i must be finite and strictly positive",
                .diagnostic_value=x[i],
            });
        }
        const Real lxi = std::log(x[i]);
        log_y += model.beta[i] * lxi;
        for (std::size_t j = 0; j < d; ++j) {
            const Real g_ij = model.gamma[i * d + j];
            if (!std::isfinite(g_ij) || !std::isfinite(x[j]) || x[j] <= 0.0) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::NonFiniteInput,
                    .context="Translog gamma/x contains invalid values",
                    .diagnostic_value=g_ij,
                });
            }
            log_y += 0.5 * g_ij * lxi * std::log(x[j]);
        }
    }
    const Real y = std::exp(log_y);
    if (!std::isfinite(y)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Translog output overflowed binary64",
            .diagnostic_value=log_y,
        });
    }

    // Effective elasticity e_i(x) = d(ln Y)/d(ln x_i) = beta_i + 0.5 * sum_j (gamma_ij + gamma_ji) ln(x_j).
    auto elasticity = [&](std::size_t i) noexcept -> Real {
        Real e = model.beta[i];
        for (std::size_t j = 0; j < d; ++j) {
            e += 0.5 * (model.gamma[i * d + j] + model.gamma[j * d + i]) * std::log(x[j]);
        }
        return e;
    };

    if (out_grad.size() >= d) {
        for (std::size_t i = 0; i < d; ++i) {
            out_grad[i] = y * elasticity(i) / x[i];
        }
    }
    if (!out_hess.empty() && d <= (std::numeric_limits<std::size_t>::max() / d) && out_hess.size() >= d * d) {
        for (std::size_t i = 0; i < d; ++i) {
            const Real ei = elasticity(i);
            for (std::size_t j = 0; j < d; ++j) {
                const Real ej = elasticity(j);
                const Real sym_g = 0.5 * (model.gamma[i * d + j] + model.gamma[j * d + i]);
                const Real delta_ij = (i == j) ? 1.0 : 0.0;
                out_hess[i * d + j] = y * (ei * ej + sym_g - delta_ij * ei) / (x[i] * x[j]);
            }
        }
    }
    return y;
}

// ============================================================================
// 4. Householder-QR Gamma GLM IRLS & Retransformation (§6.2)
// ============================================================================

PlanResult<GammaGlmFitResult> fit_gamma_glm_irls_qr(
    std::span<const Real> x_row_major,
    std::size_t n_rows,
    std::size_t n_cols,
    std::span<const Real> y,
    std::span<Real> out_beta,
    ScratchArena scratch,
    std::uint32_t max_iter,
    Real tol) noexcept {
    if (n_rows == 0uz || n_cols == 0uz || n_rows < n_cols ||
        n_rows > (std::numeric_limits<std::size_t>::max() / n_cols) ||
        x_row_major.size() != n_rows * n_cols || y.size() != n_rows ||
        out_beta.size() < n_cols) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="Gamma GLM IRLS requires n_rows >= n_cols >= 1 and matching spans",
            .diagnostic_value=static_cast<Real>(n_rows),
        });
    }
    for (Real yi : y) {
        if (!std::isfinite(yi) || yi <= 0.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Gamma GLM response y_i must be finite and strictly positive",
                .diagnostic_value=yi,
            });
        }
    }

    auto a_res = scratch.allocate<Real>(n_rows * n_cols);
    auto z_res = scratch.allocate<Real>(n_rows);
    auto next_beta_res = scratch.allocate<Real>(n_cols);
    if (!a_res || !z_res || !next_beta_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="Gamma GLM IRLS exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(n_rows * n_cols),
        });
    }
    auto a_work = *a_res;
    auto z_work = *z_res;
    auto next_beta = *next_beta_res;

    // Initialize beta by OLS on log(y) via Householder QR.
    std::ranges::copy(x_row_major, a_work.begin());
    for (std::size_t i = 0; i < n_rows; ++i) {
        z_work[i] = std::log(y[i]);
    }
    if (auto init_res = solve_householder_qr(a_work, z_work, n_rows, n_cols, out_beta); !init_res) {
        return std::unexpected(init_res.error());
    }

    // For a log-link Gamma GLM, the IRLS weight w_i = (d mu / d eta)^2 / V(mu) = mu^2 / mu^2 = 1.0!
    // The working response is z_i = eta_i + (y_i - mu_i) / mu_i.
    GammaGlmFitResult fit{};
    for (std::uint32_t iter = 1; iter <= max_iter; ++iter) {
        std::ranges::copy(x_row_major, a_work.begin());
        for (std::size_t i = 0; i < n_rows; ++i) {
            Real eta = 0.0;
            for (std::size_t j = 0; j < n_cols; ++j) {
                eta += x_row_major[i * n_cols + j] * out_beta[j];
            }
            const Real mu = std::exp(std::clamp(eta, -50.0, 50.0));
            z_work[i] = eta + (y[i] - mu) / mu;
        }

        if (auto qr_res = solve_householder_qr(a_work, z_work, n_rows, n_cols, next_beta); !qr_res) {
            return std::unexpected(qr_res.error());
        }

        Real max_delta = 0.0;
        for (std::size_t j = 0; j < n_cols; ++j) {
            const Real delta = std::abs(next_beta[j] - out_beta[j]);
            if (delta > max_delta) {
                max_delta = delta;
            }
            out_beta[j] = next_beta[j];
        }
        fit.iterations = iter;
        fit.max_delta = max_delta;
        if (max_delta <= tol) {
            fit.converged = true;
            return fit;
        }
    }
    return fit;
}

PlanResult<Real> duan_smearing_factor(std::span<const Real> log_residuals) noexcept {
    if (log_residuals.empty()) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="duan_smearing_factor requires at least one residual",
            .diagnostic_value=0.0,
        });
    }
    Real sum_expm1 = 0.0;
    for (Real r : log_residuals) {
        if (!std::isfinite(r)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="duan_smearing_factor received non-finite residual",
                .diagnostic_value=r,
            });
        }
        // Summing expm1(r) preserves precision when residuals are near zero.
        sum_expm1 += std::expm1(r);
    }
    return 1.0 + sum_expm1 / static_cast<Real>(log_residuals.size());
}

PlanResult<Real> lognormal_retransform(Real log_mu, Real sigma_sq) noexcept {
    if (!std::isfinite(log_mu) || !std::isfinite(sigma_sq) || sigma_sq < 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="lognormal_retransform requires finite log_mu and sigma_sq >= 0",
            .diagnostic_value=sigma_sq,
        });
    }
    return std::exp(log_mu + 0.5 * sigma_sq);
}

}  // namespace gravity::plan
