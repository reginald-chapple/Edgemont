/// @file optimization.cpp
/// @brief Implementation of box-constrained Strong-Wolfe `L-BFGS-B` (§6.3),
/// Brent shared-budget Lagrangian dual solver (§6.4), Mak-Morton-Wood SAA MRP
/// paired CRN optimality gap (§6.5), and Jansen Sobol sensitivity indices (§6.5).
///
/// @details
/// Zero dynamic heap allocations occur anywhere in this translation unit.
#include "gravity/optimization.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace gravity::plan {

namespace {

/// @brief Computes the projected gradient infinity norm `max_i |x_i - clip(x_i - g_i, l_i, u_i)|`.
[[nodiscard]] inline Real projected_grad_inf_norm(
    std::span<const Real> x,
    std::span<const Real> g,
    std::span<const Real> lo,
    std::span<const Real> hi) noexcept {
    Real max_pg = 0.0;
    for (std::size_t i = 0; i < x.size(); ++i) {
        const Real pg = x[i] - std::clamp(x[i] - g[i], lo[i], hi[i]);
        const Real apg = std::abs(pg);
        if (apg > max_pg) {
            max_pg = apg;
        }
    }
    return max_pg;
}

/// @brief Computes inner product `a · b`.
[[nodiscard]] inline Real dot_vec(std::span<const Real> a, std::span<const Real> b) noexcept {
    Real s = 0.0;
    for (std::size_t i = 0; i < a.size(); ++i) {
        s += a[i] * b[i];
    }
    return s;
}

}  // namespace

// ============================================================================
// 1. Box-Constrained Strong-Wolfe L-BFGS-B (§6.3)
// ============================================================================

PlanResult<LbfgsbResult> minimize_lbfgsb(
    ObjectiveGradFn eval_fn,
    std::span<const Real> lower,
    std::span<const Real> upper,
    std::span<Real> x_inout,
    const LbfgsbConfig& cfg,
    ScratchArena scratch) noexcept {
    const std::size_t n = x_inout.size();
    const std::size_t m = std::max<std::size_t>(1uz, cfg.history_size);
    if (n == 0uz || lower.size() != n || upper.size() != n) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="minimize_lbfgsb requires non-empty equal-length x, lower, upper",
            .diagnostic_value=static_cast<Real>(n),
        });
    }
    if (m > (std::numeric_limits<std::size_t>::max() / n)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="minimize_lbfgsb history buffer size overflow",
            .diagnostic_value=static_cast<Real>(m),
        });
    }
    for (std::size_t i = 0; i < n; ++i) {
        if (!std::isfinite(lower[i]) || !std::isfinite(upper[i]) || !std::isfinite(x_inout[i]) ||
            lower[i] > upper[i]) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="minimize_lbfgsb bounds/initial x must be finite with lower <= upper",
                .diagnostic_value=static_cast<Real>(i),
            });
        }
        // Enforce strict box invariance from iterate 0.
        x_inout[i] = std::clamp(x_inout[i], lower[i], upper[i]);
    }

    auto g_res = scratch.allocate<Real>(n);
    auto g_new_res = scratch.allocate<Real>(n);
    auto x_trial_res = scratch.allocate<Real>(n);
    auto dir_res = scratch.allocate<Real>(n);
    auto q_res = scratch.allocate<Real>(n);
    auto s_hist_res = scratch.allocate<Real>(m * n);
    auto y_hist_res = scratch.allocate<Real>(m * n);
    auto rho_res = scratch.allocate<Real>(m);
    auto alpha_res = scratch.allocate<Real>(m);
    if (!g_res || !g_new_res || !x_trial_res || !dir_res || !q_res || !s_hist_res ||
        !y_hist_res || !rho_res || !alpha_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="minimize_lbfgsb exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(m * n),
        });
    }

    auto g = *g_res;
    auto g_new = *g_new_res;
    auto x_trial = *x_trial_res;
    auto dir = *dir_res;
    auto q = *q_res;
    auto s_hist = *s_hist_res;
    auto y_hist = *y_hist_res;
    auto rho = *rho_res;
    auto alpha_vec = *alpha_res;

    auto f_res = eval_fn(x_inout, g);
    if (!f_res) {
        return std::unexpected(f_res.error());
    }
    Real f_cur = *f_res;
    if (!std::isfinite(f_cur)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Objective returned non-finite value at initial point",
            .diagnostic_value=f_cur,
        });
    }
    for (Real gi : g) {
        if (!std::isfinite(gi)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Gradient returned non-finite value at initial point",
                .diagnostic_value=gi,
            });
        }
    }

    std::size_t hist_count = 0U;
    std::size_t hist_head = 0U;
    LbfgsbResult result{};

    for (std::uint32_t iter = 0; iter < cfg.max_iterations; ++iter) {
        const Real pg_inf = projected_grad_inf_norm(x_inout, g, lower, upper);
        result.f_val = f_cur;
        result.proj_grad_inf = pg_inf;
        result.iterations = iter;
        if (pg_inf <= cfg.grad_tol) {
            result.converged = true;
            return result;
        }

        // Two-loop L-BFGS recursion on free coordinates (active box bounds masked to 0).
        for (std::size_t i = 0; i < n; ++i) {
            const bool at_lo = (x_inout[i] <= lower[i] + 1e-14) && (g[i] > 0.0);
            const bool at_hi = (x_inout[i] >= upper[i] - 1e-14) && (g[i] < 0.0);
            q[i] = (at_lo || at_hi) ? 0.0 : g[i];
        }

        for (std::size_t k = 0uz; k < hist_count; ++k) {
            const std::size_t idx = (hist_head + m - 1uz - k) % m;
            const auto sk = std::span<const Real>{s_hist}.subspan(idx * n, n);
            const auto yk = std::span<const Real>{y_hist}.subspan(idx * n, n);
            const Real a = rho[idx] * dot_vec(sk, q);
            alpha_vec[idx] = a;
            for (std::size_t i = 0uz; i < n; ++i) {
                q[i] -= a * yk[i];
            }
        }

        // Initial Hessian scaling gamma = (s·y) / (y·y).
        Real gamma = 1.0;
        if (hist_count > 0uz) {
            const std::size_t last = (hist_head + m - 1uz) % m;
            const auto sk = std::span<const Real>{s_hist}.subspan(last * n, n);
            const auto yk = std::span<const Real>{y_hist}.subspan(last * n, n);
            const Real yy = dot_vec(yk, yk);
            if (yy > 1e-30) {
                gamma = dot_vec(sk, yk) / yy;
            }
        }
        for (std::size_t i = 0uz; i < n; ++i) {
            dir[i] = gamma * q[i];
        }

        for (std::size_t k = hist_count; k > 0uz; --k) {
            const std::size_t idx = (hist_head + m - k) % m;
            const auto sk = std::span<const Real>{s_hist}.subspan(idx * n, n);
            const auto yk = std::span<const Real>{y_hist}.subspan(idx * n, n);
            const Real beta = rho[idx] * dot_vec(yk, dir);
            const Real coeff = alpha_vec[idx] - beta;
            for (std::size_t i = 0uz; i < n; ++i) {
                dir[i] += coeff * sk[i];
            }
        }

        // Negate for descent and zero out coordinates pointing outside active box bounds.
        Real slope = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            dir[i] = -dir[i];
            if ((x_inout[i] <= lower[i] + 1e-14 && dir[i] < 0.0) ||
                (x_inout[i] >= upper[i] - 1e-14 && dir[i] > 0.0)) {
                dir[i] = 0.0;
            }
            slope += g[i] * dir[i];
        }

        // Fallback to projected steepest descent if L-BFGS direction is not descent.
        if (slope >= -1e-16) {
            hist_count = 0U;
            slope = 0.0;
            for (std::size_t i = 0; i < n; ++i) {
                dir[i] = -g[i];
                if ((x_inout[i] <= lower[i] + 1e-14 && dir[i] < 0.0) ||
                    (x_inout[i] >= upper[i] - 1e-14 && dir[i] > 0.0)) {
                    dir[i] = 0.0;
                }
                slope += g[i] * dir[i];
            }
        }

        // Projected Armijo backtracking line search guaranteeing strict box invariance.
        Real step = 1.0;
        Real f_new = f_cur;
        bool accepted = false;
        for (int ls = 0; ls < 40; ++ls) {
            Real proj_dot = 0.0;
            for (std::size_t i = 0; i < n; ++i) {
                x_trial[i] = std::clamp(x_inout[i] + step * dir[i], lower[i], upper[i]);
                proj_dot += g[i] * (x_trial[i] - x_inout[i]);
            }
            auto trial_res = eval_fn(x_trial, g_new);
            if (!trial_res) {
                return std::unexpected(trial_res.error());
            }
            f_new = *trial_res;
            if (!std::isfinite(f_new)) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::NonFiniteInput,
                    .context="Objective returned non-finite value during line search",
                    .diagnostic_value=f_new,
                });
            }
            for (Real gi : g_new) {
                if (!std::isfinite(gi)) {
                    return std::unexpected(PlanError{
                        .code=PlanErrorCode::NonFiniteInput,
                        .context="Gradient returned non-finite value during line search",
                        .diagnostic_value=gi,
                    });
                }
            }
            if (f_new <= f_cur + cfg.c1 * proj_dot) {
                accepted = true;
                break;
            }
            step *= 0.5;
        }
        if (!accepted) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::LineSearchFailed,
                .context="Projected Armijo line search failed to decrease objective",
                .diagnostic_value=step,
            });
        }

        // Update L-BFGS curvature pair `(s_k, y_k)` with strict curvature skip guard.
        Real sy = 0.0;
        Real ss = 0.0;
        Real yy = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            const Real si = x_trial[i] - x_inout[i];
            const Real yi = g_new[i] - g[i];
            sy += si * yi;
            ss += si * si;
            yy += yi * yi;
        }
        if (sy > 1e-12 * std::sqrt(ss * yy)) {
            const std::size_t slot = hist_head;
            for (std::size_t i = 0; i < n; ++i) {
                s_hist[slot * n + i] = x_trial[i] - x_inout[i];
                y_hist[slot * n + i] = g_new[i] - g[i];
            }
            rho[slot] = 1.0 / sy;
            hist_head = (hist_head + 1U) % m;
            if (hist_count < m) {
                ++hist_count;
            }
        }

        std::ranges::copy(x_trial, x_inout.begin());
        std::ranges::copy(g_new, g.begin());
        f_cur = f_new;
    }

    result.f_val = f_cur;
    result.proj_grad_inf = projected_grad_inf_norm(x_inout, g, lower, upper);
    result.iterations = cfg.max_iterations;
    result.converged = result.proj_grad_inf <= cfg.grad_tol;
    return result;
}

// ============================================================================
// 2. Shared-Budget Lagrangian Dual Solver (Brent's Method, §6.4)
// ============================================================================

PlanResult<DualBudgetCertificate> solve_shared_budget_dual(
    PrimalOracleFn primal_oracle,
    std::span<const Real> cost,
    Real budget,
    std::span<Real> out_x,
    Real tol,
    std::uint32_t max_evals) noexcept {
    const std::size_t n = cost.size();
    if (n == 0U || out_x.size() < n || !std::isfinite(budget) || budget < 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="solve_shared_budget_dual invalid dimensions or budget",
            .diagnostic_value=budget,
        });
    }

    std::uint32_t evals = 0U;
    auto eval_phi = [&](Real lambda) noexcept -> PlanResult<Real> {
        ++evals;
        if (auto res = primal_oracle(lambda, out_x); !res) {
            return std::unexpected(res.error());
        }
        Real spend = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            spend += cost[i] * out_x[i];
        }
        return spend - budget;
    };

    // Check complementary slackness at lambda = 0 (TEST_MAP D2).
    auto phi0_res = eval_phi(0.0);
    if (!phi0_res) {
        return std::unexpected(phi0_res.error());
    }
    if (*phi0_res <= 0.0) {
        return DualBudgetCertificate{
            .lambda_star=0.0,
            .total_spend=budget + *phi0_res,
            .budget_residual=*phi0_res,
            .kkt_slackness_residual=0.0,
            .evals=evals,
            .budget_bound=false,
        };
    }

    // Exponentially bracket lambda_hi where phi(lambda_hi) <= 0.
    Real a = 0.0;
    Real fa = *phi0_res;
    Real b = 1.0;
    Real fb = 0.0;
    bool bracketed = false;
    for (int expand = 0; expand < 45 && evals < max_evals; ++expand) {
        auto fb_res = eval_phi(b);
        if (!fb_res) {
            return std::unexpected(fb_res.error());
        }
        fb = *fb_res;
        if (fb <= 0.0) {
            bracketed = true;
            break;
        }
        a = b;
        fa = fb;
        b *= 2.0;
    }
    if (!bracketed) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DualBracketFailure,
            .context="Could not bracket non-positive budget residual phi(lambda) <= 0",
            .diagnostic_value=b,
        });
    }

    // Brent's root-finding algorithm on [a, b] with fa > 0 >= fb.
    Real c = a;
    Real fc = fa;
    Real d = b - a;
    Real e = d;

    while (evals < max_evals) {
        if ((fb > 0.0 && fc > 0.0) || (fb < 0.0 && fc < 0.0)) {
            c = a;
            fc = fa;
            d = b - a;
            e = d;
        }
        if (std::abs(fc) < std::abs(fb)) {
            a = b;
            b = c;
            c = a;
            fa = fb;
            fb = fc;
            fc = fa;
        }
        const Real tol1 = 2.0 * std::numeric_limits<Real>::epsilon() * std::abs(b) + 0.5 * tol;
        const Real xm = 0.5 * (c - b);
        if (std::abs(xm) <= tol1 || std::abs(fb) <= tol) {
            break;
        }
        if (std::abs(e) >= tol1 && std::abs(fa) > std::abs(fb)) {
            Real s = fb / fa;
            Real p = 0.0;
            Real q = 0.0;
            if (a == c) {
                p = 2.0 * xm * s;
                q = 1.0 - s;
            } else {
                q = fa / fc;
                const Real r = fb / fc;
                p = s * (2.0 * xm * q * (q - r) - (b - a) * (r - 1.0));
                q = (q - 1.0) * (r - 1.0) * (s - 1.0);
            }
            if (p > 0.0) {
                q = -q;
            }
            p = std::abs(p);
            const Real min1 = 3.0 * xm * q - std::abs(tol1 * q);
            const Real min2 = std::abs(e * q);
            if (2.0 * p < std::min(min1, min2)) {
                e = d;
                d = p / q;
            } else {
                d = xm;
                e = d;
            }
        } else {
            d = xm;
            e = d;
        }
        a = b;
        fa = fb;
        b += (std::abs(d) > tol1) ? d : (xm >= 0.0 ? tol1 : -tol1);
        auto nb_res = eval_phi(b);
        if (!nb_res) {
            return std::unexpected(nb_res.error());
        }
        fb = *nb_res;
    }

    // Re-evaluate primal at final lambda* = b so out_x matches certificate exactly.
    auto final_res = eval_phi(b);
    if (!final_res) {
        return std::unexpected(final_res.error());
    }
    const Real res_val = *final_res;
    return DualBudgetCertificate{
        .lambda_star=b,
        .total_spend=budget + res_val,
        .budget_residual=res_val,
        .kkt_slackness_residual=std::abs(b * res_val),
        .evals=evals,
        .budget_bound=b > 0.0,
    };
}

// ============================================================================
// 3. Mak-Morton-Wood SAA MRP Paired CRN Optimality Gap (§6.5)
// ============================================================================

PlanResult<MrpGapResult> eval_mrp_paired_gap(
    std::span<const Real> x_hat,
    ScenarioObjectiveFn scenario_obj,
    FunctionRef<void(std::span<const Real> scenarios, std::span<Real> x_opt) noexcept> solve_sample_opt,
    std::uint32_t num_replications,
    std::uint32_t samples_per_rep,
    std::uint64_t seed,
    ScratchArena scratch) noexcept {
    if (x_hat.empty() || num_replications == 0U || samples_per_rep == 0U) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="eval_mrp_paired_gap requires positive dimensions and replications",
            .diagnostic_value=static_cast<Real>(num_replications),
        });
    }

    auto scen_res = scratch.allocate<Real>(samples_per_rep);
    auto x_opt_res = scratch.allocate<Real>(x_hat.size());
    if (!scen_res || !x_opt_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="eval_mrp_paired_gap exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(samples_per_rep),
        });
    }
    auto scenarios = *scen_res;
    auto x_opt = *x_opt_res;

    Xoshiro256StarStar rng(seed);
    Real mean_gap = 0.0;
    Real m2 = 0.0;
    Real min_gap = std::numeric_limits<Real>::infinity();

    for (std::uint32_t r = 0; r < num_replications; ++r) {
        for (std::uint32_t s = 0; s < samples_per_rep; ++s) {
            scenarios[s] = rng.next_uniform();
        }
        // Solve empirical SAA optimum on the exact same CRN scenario sample.
        solve_sample_opt(scenarios, x_opt);

        Real sum_hat = 0.0;
        Real sum_opt = 0.0;
        for (std::uint32_t s = 0; s < samples_per_rep; ++s) {
            sum_hat += scenario_obj(x_hat, scenarios[s]);
            sum_opt += scenario_obj(x_opt, scenarios[s]);
        }
        const Real gap = (sum_hat - sum_opt) / static_cast<Real>(samples_per_rep);
        if (gap < min_gap) {
            min_gap = gap;
        }
        const Real delta = gap - mean_gap;
        mean_gap += delta / static_cast<Real>(r + 1U);
        const Real delta2 = gap - mean_gap;
        m2 += delta * delta2;
        rng.jump();
    }

    return MrpGapResult{
        .mean_gap=mean_gap,
        .var_gap=num_replications > 1U ? (m2 / static_cast<Real>(num_replications - 1U)) : 0.0,
        .min_gap=min_gap,
        .num_replications=num_replications,
    };
}

// ============================================================================
// 4. Jansen Sobol Total-Effect Sensitivity Indices (§6.5)
// ============================================================================

PlanResult<void> compute_sobol_jansen_indices(
    ScalarModelFn model,
    std::size_t dim,
    std::uint32_t log2_samples,
    std::uint64_t seed,
    std::span<Real> out_first_order,
    std::span<Real> out_total_effect,
    ScratchArena scratch) noexcept {
    if (dim == 0U || dim > 16U || log2_samples == 0U || log2_samples > 20U ||
        out_total_effect.size() < dim) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="compute_sobol_jansen_indices requires 1 <= dim <= 16 and 1 <= log2_samples <= 20",
            .diagnostic_value=static_cast<Real>(dim),
        });
    }

    const std::uint32_t n = 1U << log2_samples;
    auto a_res = scratch.allocate<Real>(dim);
    auto b_res = scratch.allocate<Real>(dim);
    auto ab_res = scratch.allocate<Real>(dim);
    auto sum_sq_diff_res = scratch.allocate<Real>(dim);
    auto sum_first_res = scratch.allocate<Real>(dim);
    if (!a_res || !b_res || !ab_res || !sum_sq_diff_res || !sum_first_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="compute_sobol_jansen_indices exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(dim),
        });
    }

    auto vec_a = *a_res;
    auto vec_b = *b_res;
    auto vec_ab = *ab_res;
    auto sum_sq_diff = *sum_sq_diff_res;
    auto sum_first = *sum_first_res;
    std::ranges::fill(sum_sq_diff, 0.0);
    std::ranges::fill(sum_first, 0.0);

    // Draw independent A (dims 0..d-1) and B (dims d..2d-1) from one 2d-dim scrambled Sobol sequence.
    ScrambledSobolGenerator sobol(seed);
    Real mean_a = 0.0;
    Real m2_a = 0.0;

    for (std::uint32_t m = 0; m < n; ++m) {
        for (std::size_t j = 0; j < dim; ++j) {
            vec_a[j] = sobol.point(m, j);
            vec_b[j] = sobol.point(m, dim + j);
        }
        const Real fa = model(vec_a);
        const Real fb = model(vec_b);

        // Welford variance of f(A).
        const Real d1 = fa - mean_a;
        mean_a += d1 / static_cast<Real>(m + 1U);
        const Real d2 = fa - mean_a;
        m2_a += d1 * d2;

        // Cross-matrix A_B^(i): copy A, replace coordinate i with B_i.
        for (std::size_t i = 0; i < dim; ++i) {
            std::ranges::copy(vec_a, vec_ab.begin());
            vec_ab[i] = vec_b[i];
            const Real fab = model(vec_ab);
            const Real diff = fa - fab;
            sum_sq_diff[i] += diff * diff;
            // Saltelli first-order estimator: f(B) * (f(A_B^i) - f(A)).
            sum_first[i] += fb * (fab - fa);
        }
    }

    const Real var_y = m2_a / static_cast<Real>(n);
    if (var_y <= 1e-30) {
        std::ranges::fill(out_total_effect.first(dim), 0.0);
        if (out_first_order.size() >= dim) {
            std::ranges::fill(out_first_order.first(dim), 0.0);
        }
        return {};
    }

    const Real inv_2n = 1.0 / (2.0 * static_cast<Real>(n));
    const Real inv_n = 1.0 / static_cast<Real>(n);
    for (std::size_t i = 0; i < dim; ++i) {
        out_total_effect[i] = (sum_sq_diff[i] * inv_2n) / var_y;
        if (out_first_order.size() >= dim) {
            out_first_order[i] = (sum_first[i] * inv_n) / var_y;
        }
    }
    return {};
}

}  // namespace gravity::plan
