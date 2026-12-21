/// @file cvar_milp.cpp
/// @brief Pure ISO C++23 implementation of Rockafellar-Uryasev CVaR_alpha MILP
/// (Two-Phase Simplex LP + best-first Branch-and-Bound + independent feasibility
/// audit), EVPI fast-reject gate, Sobol standard-normal scenario generation, and
/// comparative posture ranking.

#include "gravity/cvar_milp.hpp"
#include "gravity/qmc.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <queue>
#include <utility>
#include <vector>

namespace gravity::plan {
namespace {

constexpr Real kFeasTol = 1e-6;
constexpr Real kIntTol = 1e-5;
constexpr Real kPivotTol = 1e-10;
constexpr Real kReducedCostTol = 1e-9;

[[nodiscard]] inline bool is_finite(Real v) noexcept {
    return std::isfinite(v);
}

[[nodiscard]] inline PlanError make_err(PlanErrorCode code, std::string_view msg, Real val = 0.0) noexcept {
    return PlanError{.code=code, .context=msg, .diagnostic_value=val};
}

/// @brief Exact empirical (VaR_alpha, CVaR_alpha) matching Rockafellar-Uryasev (2002) Eq. (8).
[[nodiscard]] std::pair<Real, Real> compute_empirical_var_cvar(
    const std::vector<Real>& losses,
    const std::vector<Real>& probs,
    Real alpha) {
    const std::size_t s = losses.size();
    std::vector<std::pair<Real, Real>> pairs(s);
    for (std::size_t i = 0; i < s; ++i) {
        pairs[i] = {losses[i], probs[i]};
    }
    std::ranges::sort(pairs, [](const auto& a, const auto& b) noexcept {
        return a.first < b.first;
    });

    Real cum_prob = 0.0;
    Real var_alpha = pairs[s - 1].first;
    std::size_t split_idx = s - 1;
    for (std::size_t i = 0; i < s; ++i) {
        cum_prob += pairs[i].second;
        if (cum_prob >= alpha - 1e-12) {
            var_alpha = pairs[i].first;
            split_idx = i;
            break;
        }
    }

    Real tail_weighted_sum = std::max(0.0, cum_prob - alpha) * var_alpha;
    for (std::size_t i = split_idx + 1; i < s; ++i) {
        tail_weighted_sum = std::fma(pairs[i].first, pairs[i].second, tail_weighted_sum);
    }
    const Real cvar_alpha = tail_weighted_sum / (1.0 - alpha);
    return {var_alpha, cvar_alpha};
}

enum class LpStatus : std::uint8_t {
    Optimal,
    Infeasible,
    Unbounded,
    MaxIterations,
};

struct LpResult {
    LpStatus status = LpStatus::Infeasible;
    Real objective = -std::numeric_limits<Real>::infinity();
    std::vector<Real> x{};
};

/// @brief Runs simplex pivoting on a tableau of shape `(m + 1) x (total_cols + 1)`
/// maximizing the last row (objective row stores `-c` in reduced-cost convention:
/// entering column has `tableau[m][col] < -kReducedCostTol`, using Bland's rule).
[[nodiscard]] LpStatus run_simplex_tableau(
    std::vector<Real>& tab,
    std::size_t m,
    std::size_t num_vars,
    std::vector<std::size_t>& basis,
    std::size_t max_iters) {
    const std::size_t stride = num_vars + 1;
    const std::size_t rhs_col = num_vars;

    auto pivot = [&](std::size_t pivot_row, std::size_t pivot_col) {
        const Real piv = tab[pivot_row * stride + pivot_col];
        const Real inv_piv = 1.0 / piv;
        for (std::size_t j = 0; j <= num_vars; ++j) {
            tab[pivot_row * stride + j] *= inv_piv;
        }
        tab[pivot_row * stride + pivot_col] = 1.0;

        for (std::size_t i = 0; i <= m; ++i) {
            if (i == pivot_row) {
                continue;
            }
            const Real factor = tab[i * stride + pivot_col];
            if (std::abs(factor) <= 1e-15) {
                continue;
            }
            for (std::size_t j = 0; j <= num_vars; ++j) {
                tab[i * stride + j] -= factor * tab[pivot_row * stride + j];
            }
            tab[i * stride + pivot_col] = 0.0;
        }
        basis[pivot_row] = pivot_col;
    };

    for (std::size_t iter = 0; iter < max_iters; ++iter) {
        // Choose entering column: most negative reduced cost (switch to Bland after half iterations).
        std::size_t enter = num_vars;
        if (iter < max_iters / 2) {
            Real best_rc = -kReducedCostTol;
            for (std::size_t j = 0; j < num_vars; ++j) {
                const Real rc = tab[m * stride + j];
                if (rc < best_rc) {
                    best_rc = rc;
                    enter = j;
                }
            }
        } else {
            for (std::size_t j = 0; j < num_vars; ++j) {
                if (tab[m * stride + j] < -kReducedCostTol) {
                    enter = j;
                    break;
                }
            }
        }

        if (enter == num_vars) {
            return LpStatus::Optimal;
        }

        // Minimum-ratio test with Bland tie-breaking on smallest leaving basis index.
        std::size_t leave = m;
        Real min_ratio = std::numeric_limits<Real>::infinity();
        for (std::size_t i = 0; i < m; ++i) {
            const Real a_ie = tab[i * stride + enter];
            if (a_ie > kPivotTol) {
                const Real rhs = std::max(0.0, tab[i * stride + rhs_col]);
                const Real ratio = rhs / a_ie;
                if (ratio < min_ratio - 1e-12 ||
                    (std::abs(ratio - min_ratio) <= 1e-12 &&
                     (leave == m || basis[i] < basis[leave]))) {
                    min_ratio = ratio;
                    leave = i;
                }
            }
        }

        if (leave == m) {
            return LpStatus::Unbounded;
        }

        pivot(leave, enter);
    }
    return LpStatus::MaxIterations;
}

/// @brief Solves the Rockafellar-Uryasev CVaR LP relaxation for fixed node box bounds
/// `node_lb[0..n-1] <= x[0..n-1] <= node_ub[0..n-1]`.
///
/// Variables in shifted non-negative form:
///   - `dx_i = x_i - node_lb[i] >= 0` (`i = 0..n-1`) with `dx_i <= node_ub[i] - node_lb[i]`
///   - `zeta_pos >= 0`, `zeta_neg >= 0` (`zeta = zeta_pos - zeta_neg`)
///   - `z_s >= 0` (`s = 0..S-1`)
[[nodiscard]] LpResult solve_cvar_lp_relaxation(
    const CvarMilpProblemView& prob,
    const std::vector<Real>& probs,
    const std::vector<Real>& node_lb,
    const std::vector<Real>& node_ub) {
    const std::size_t n = prob.num_vars;
    const std::size_t s = prob.num_scenarios;
    const Real inv_tail = 1.0 / (1.0 - prob.alpha);

    for (std::size_t i = 0; i < n; ++i) {
        if (node_lb[i] > node_ub[i] + kFeasTol) {
            return LpResult{.status=LpStatus::Infeasible, .objective=-std::numeric_limits<Real>::infinity(), .x={}};
        }
    }

    // Structural variables: [dx_0..dx_{n-1}, zeta_pos, zeta_neg, z_0..z_{s-1}].
    const std::size_t zeta_pos_col = n;
    const std::size_t zeta_neg_col = n + 1;
    const std::size_t z_start_col = n + 2;
    const std::size_t n_struct = n + 2 + s;

    // Collect inequality rows `row_coeffs * y <= row_rhs`.
    struct Row {
        std::vector<Real> a;
        Real b = 0.0;
    };
    std::vector<Row> rows;
    rows.reserve(n + s + prob.num_inequalities + (prob.has_cvar_cap ? 1 : 0));

    // 1. Variable upper bounds: dx_i <= node_ub[i] - node_lb[i].
    for (std::size_t i = 0; i < n; ++i) {
        Row r;
        r.a.assign(n_struct, 0.0);
        r.a[i] = 1.0;
        r.b = std::max(0.0, node_ub[i] - node_lb[i]);
        rows.push_back(std::move(r));
    }

    // 2. Scenario epigraph constraints: L_s^T dx - zeta_pos + zeta_neg - z_s <= -d_s - L_s^T node_lb.
    for (std::size_t sc = 0; sc < s; ++sc) {
        Row r;
        r.a.assign(n_struct, 0.0);
        Real lb_shift = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            const Real coeff = prob.scenario_losses_row_major[sc * n + i];
            r.a[i] = coeff;
            lb_shift += coeff * node_lb[i];
        }
        r.a[zeta_pos_col] = -1.0;
        r.a[zeta_neg_col] = 1.0;
        r.a[z_start_col + sc] = -1.0;
        const Real offset = prob.scenario_offsets.empty() ? 0.0 : prob.scenario_offsets[sc];
        r.b = -offset - lb_shift;
        rows.push_back(std::move(r));
    }

    // 3. Problem linear inequalities: A_ineq dx <= b_ineq - A_ineq node_lb.
    for (std::size_t k = 0; k < prob.num_inequalities; ++k) {
        Row r;
        r.a.assign(n_struct, 0.0);
        Real lb_shift = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            const Real coeff = prob.ineq_coeffs_row_major[k * n + i];
            r.a[i] = coeff;
            lb_shift += coeff * node_lb[i];
        }
        r.b = prob.ineq_rhs[k] - lb_shift;
        rows.push_back(std::move(r));
    }

    // 4. Optional hard CVaR cap: zeta_pos - zeta_neg + (1/(1-alpha)) sum_s p_s z_s <= cvar_cap.
    if (prob.has_cvar_cap) {
        Row r;
        r.a.assign(n_struct, 0.0);
        r.a[zeta_pos_col] = 1.0;
        r.a[zeta_neg_col] = -1.0;
        for (std::size_t sc = 0; sc < s; ++sc) {
            r.a[z_start_col + sc] = probs[sc] * inv_tail;
        }
        r.b = prob.cvar_cap;
        rows.push_back(std::move(r));
    }

    const std::size_t m = rows.size();
    // Each row `i` gets a slack variable `sl_i >= 0`. Rows with `b < 0` are negated
    // (`-a * y - sl_i + art_k = -b >= 0`) and receive an artificial variable for Phase I.
    std::vector<std::size_t> art_for_row(m, std::numeric_limits<std::size_t>::max());
    std::size_t num_art = 0;
    for (std::size_t i = 0; i < m; ++i) {
        if (rows[i].b < -1e-12) {
            art_for_row[i] = num_art++;
        }
    }

    const std::size_t total_phase1_vars = n_struct + m + num_art;
    const std::size_t stride1 = total_phase1_vars + 1;
    std::vector<Real> tab((m + 1) * stride1, 0.0);
    std::vector<std::size_t> basis(m, 0);

    for (std::size_t i = 0; i < m; ++i) {
        const std::size_t slack_col = n_struct + i;
        if (art_for_row[i] == std::numeric_limits<std::size_t>::max()) {
            for (std::size_t j = 0; j < n_struct; ++j) {
                tab[i * stride1 + j] = rows[i].a[j];
            }
            tab[i * stride1 + slack_col] = 1.0;
            tab[i * stride1 + total_phase1_vars] = std::max(0.0, rows[i].b);
            basis[i] = slack_col;
        } else {
            const std::size_t art_col = n_struct + m + art_for_row[i];
            for (std::size_t j = 0; j < n_struct; ++j) {
                tab[i * stride1 + j] = -rows[i].a[j];
            }
            tab[i * stride1 + slack_col] = -1.0;
            tab[i * stride1 + art_col] = 1.0;
            tab[i * stride1 + total_phase1_vars] = -rows[i].b;
            basis[i] = art_col;
        }
    }

    const std::size_t max_lp_iters = std::max<std::size_t>(2000, 12 * (m + n_struct));

    // Phase I: maximize `-sum(art)` iff artificial variables were required.
    if (num_art > 0) {
        for (std::size_t k = 0; k < num_art; ++k) {
            tab[m * stride1 + (n_struct + m + k)] = 1.0;
        }
        // Eliminate basic artificial variables from the Phase I objective row.
        for (std::size_t i = 0; i < m; ++i) {
            if (basis[i] >= n_struct + m) {
                for (std::size_t j = 0; j <= total_phase1_vars; ++j) {
                    tab[m * stride1 + j] -= tab[i * stride1 + j];
                }
            }
        }
        const LpStatus st1 = run_simplex_tableau(tab, m, total_phase1_vars, basis, max_lp_iters);
        if (st1 != LpStatus::Optimal) {
            return LpResult{.status=st1, .objective=-std::numeric_limits<Real>::infinity(), .x={}};
        }
        // Phase I maximizes `-sum(art)`, so optimal value must be ~0.
        if (tab[m * stride1 + total_phase1_vars] < -1e-6) {
            return LpResult{.status=LpStatus::Infeasible, .objective=-std::numeric_limits<Real>::infinity(), .x={}};
        }

        // Pivot out any remaining degenerate basic artificial variables if possible.
        for (std::size_t i = 0; i < m; ++i) {
            if (basis[i] >= n_struct + m) {
                std::size_t pivot_col = n_struct + m;
                Real best_abs = kPivotTol;
                for (std::size_t j = 0; j < n_struct + m; ++j) {
                    const Real v = std::abs(tab[i * stride1 + j]);
                    if (v > best_abs) {
                        best_abs = v;
                        pivot_col = j;
                    }
                }
                if (pivot_col < n_struct + m) {
                    const Real inv_piv = 1.0 / tab[i * stride1 + pivot_col];
                    for (std::size_t j = 0; j <= total_phase1_vars; ++j) {
                        tab[i * stride1 + j] *= inv_piv;
                    }
                    for (std::size_t r = 0; r <= m; ++r) {
                        if (r == i) {
                            continue;
                        }
                        const Real factor = tab[r * stride1 + pivot_col];
                        if (std::abs(factor) > 1e-15) {
                            for (std::size_t j = 0; j <= total_phase1_vars; ++j) {
                                tab[r * stride1 + j] -= factor * tab[i * stride1 + j];
                            }
                        }
                    }
                    basis[i] = pivot_col;
                }
            }
        }
    }

    // Build Phase II tableau dropping artificial columns.
    const std::size_t total_phase2_vars = n_struct + m;
    const std::size_t stride2 = total_phase2_vars + 1;
    std::vector<Real> tab2((m + 1) * stride2, 0.0);
    for (std::size_t i = 0; i < m; ++i) {
        for (std::size_t j = 0; j < total_phase2_vars; ++j) {
            tab2[i * stride2 + j] = tab[i * stride1 + j];
        }
        tab2[i * stride2 + total_phase2_vars] = tab[i * stride1 + total_phase1_vars];
        if (basis[i] >= total_phase2_vars) {
            // Degenerate zero-row left over from an all-zero artificial row.
            basis[i] = n_struct + i;
        }
    }

    // Phase II objective row (store `-c_j` for maximization).
    Real const_obj_shift = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        tab2[m * stride2 + i] = -prob.expected_utility_coeffs[i];
        const_obj_shift += prob.expected_utility_coeffs[i] * node_lb[i];
    }
    tab2[m * stride2 + zeta_pos_col] = prob.risk_aversion;
    tab2[m * stride2 + zeta_neg_col] = -prob.risk_aversion;
    for (std::size_t sc = 0; sc < s; ++sc) {
        tab2[m * stride2 + (z_start_col + sc)] = prob.risk_aversion * probs[sc] * inv_tail;
    }

    // Canonicalize objective row by eliminating basic variables.
    for (std::size_t i = 0; i < m; ++i) {
        const std::size_t bcol = basis[i];
        const Real coeff = tab2[m * stride2 + bcol];
        if (std::abs(coeff) > 1e-15) {
            for (std::size_t j = 0; j <= total_phase2_vars; ++j) {
                tab2[m * stride2 + j] -= coeff * tab2[i * stride2 + j];
            }
            tab2[m * stride2 + bcol] = 0.0;
        }
    }

    const LpStatus st2 = run_simplex_tableau(tab2, m, total_phase2_vars, basis, max_lp_iters);
    if (st2 != LpStatus::Optimal) {
        return LpResult{.status=st2, .objective=-std::numeric_limits<Real>::infinity(), .x={}};
    }

    std::vector<Real> x_sol = node_lb;
    for (std::size_t i = 0; i < m; ++i) {
        if (basis[i] < n) {
            x_sol[basis[i]] = node_lb[basis[i]] + std::max(0.0, tab2[i * stride2 + total_phase2_vars]);
        }
    }
    for (std::size_t i = 0; i < n; ++i) {
        x_sol[i] = std::clamp(x_sol[i], node_lb[i], node_ub[i]);
    }

    const Real obj = tab2[m * stride2 + total_phase2_vars] + const_obj_shift;
    return LpResult{.status=LpStatus::Optimal, .objective=obj, .x=std::move(x_sol)};
}

/// @brief Independently audits hard feasibility (box, integrality, inequalities, CVaR cap)
/// and computes exact empirical VaR/CVaR and risk-adjusted objective.
[[nodiscard]] bool audit_candidate_solution(
    const CvarMilpProblemView& prob,
    const std::vector<Real>& probs,
    const std::vector<Real>& x,
    CvarMilpSummary& out_summary) {
    const std::size_t n = prob.num_vars;
    const std::size_t s = prob.num_scenarios;

    for (std::size_t i = 0; i < n; ++i) {
        if (!is_finite(x[i])) {
            return false;
        }
        if (x[i] < prob.lower_bounds[i] - kFeasTol || x[i] > prob.upper_bounds[i] + kFeasTol) {
            return false;
        }
        if (prob.var_kinds[i] == CvarVarKind::Binary) {
            if (std::abs(x[i] - std::round(x[i])) > kIntTol || x[i] < -kIntTol || x[i] > 1.0 + kIntTol) {
                return false;
            }
        } else if (prob.var_kinds[i] == CvarVarKind::Integer) {
            if (std::abs(x[i] - std::round(x[i])) > kIntTol) {
                return false;
            }
        }
    }

    for (std::size_t k = 0; k < prob.num_inequalities; ++k) {
        Real lhs = 0.0;
        for (std::size_t i = 0; i < n; ++i) {
            lhs = std::fma(prob.ineq_coeffs_row_major[k * n + i], x[i], lhs);
        }
        if (lhs > prob.ineq_rhs[k] + kFeasTol) {
            return false;
        }
    }

    std::vector<Real> losses(s, 0.0);
    for (std::size_t sc = 0; sc < s; ++sc) {
        Real l = prob.scenario_offsets.empty() ? 0.0 : prob.scenario_offsets[sc];
        for (std::size_t i = 0; i < n; ++i) {
            l = std::fma(prob.scenario_losses_row_major[sc * n + i], x[i], l);
        }
        losses[sc] = l;
    }

    const auto [var_alpha, cvar_alpha] = compute_empirical_var_cvar(losses, probs, prob.alpha);
    if (!is_finite(var_alpha) || !is_finite(cvar_alpha)) {
        return false;
    }
    if (prob.has_cvar_cap && cvar_alpha > prob.cvar_cap + kFeasTol) {
        return false;
    }

    Real expected_util = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        expected_util = std::fma(prob.expected_utility_coeffs[i], x[i], expected_util);
    }

    out_summary.expected_utility = expected_util;
    out_summary.var_alpha = var_alpha;
    out_summary.cvar_alpha = cvar_alpha;
    out_summary.risk_adjusted_objective = expected_util - prob.risk_aversion * cvar_alpha;
    return is_finite(out_summary.risk_adjusted_objective);
}

}  // namespace

PlanResult<CvarMilpSummary> solve_cvar_milp(
    const CvarMilpProblemView& prob,
    std::span<Real> out_x) noexcept {
    try {
        const std::size_t n = prob.num_vars;
        const std::size_t s = prob.num_scenarios;
        if (n == 0uz || s == 0uz ||
            s > (std::numeric_limits<std::size_t>::max() / n) ||
            (prob.num_inequalities > (std::numeric_limits<std::size_t>::max() / n)) ||
            prob.expected_utility_coeffs.size() != n ||
            prob.lower_bounds.size() != n ||
            prob.upper_bounds.size() != n ||
            prob.var_kinds.size() != n ||
            out_x.size() != n ||
            prob.scenario_losses_row_major.size() != s * n ||
            (!prob.scenario_offsets.empty() && prob.scenario_offsets.size() != s) ||
            (!prob.scenario_probs.empty() && prob.scenario_probs.size() != s) ||
            (prob.num_inequalities > 0uz &&
             (prob.ineq_coeffs_row_major.size() != prob.num_inequalities * n ||
              prob.ineq_rhs.size() != prob.num_inequalities))) {
            return std::unexpected(
                make_err(PlanErrorCode::DimensionMismatch, "cvar_milp dimension mismatch", static_cast<Real>(n)));
        }

        if (!is_finite(prob.alpha) || prob.alpha <= 0.0 || prob.alpha >= 1.0 ||
            !is_finite(prob.risk_aversion) || prob.risk_aversion < 0.0 ||
            (prob.has_cvar_cap && !is_finite(prob.cvar_cap))) {
            return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "cvar_milp scalar param", prob.alpha));
        }

        for (std::size_t i = 0; i < n; ++i) {
            if (!is_finite(prob.expected_utility_coeffs[i]) ||
                !is_finite(prob.lower_bounds[i]) ||
                !is_finite(prob.upper_bounds[i])) {
                return std::unexpected(
                    make_err(PlanErrorCode::NonFiniteInput, "cvar_milp var param", static_cast<Real>(i)));
            }
            if (prob.lower_bounds[i] > prob.upper_bounds[i]) {
                return std::unexpected(
                    make_err(PlanErrorCode::HardConstraintViolation, "cvar_milp lb > ub", static_cast<Real>(i)));
            }
        }
        for (const Real v : prob.scenario_losses_row_major) {
            if (!is_finite(v)) {
                return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "cvar_milp loss", v));
            }
        }
        for (const Real v : prob.scenario_offsets) {
            if (!is_finite(v)) {
                return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "cvar_milp offset", v));
            }
        }
        for (const Real v : prob.ineq_coeffs_row_major) {
            if (!is_finite(v)) {
                return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "cvar_milp ineq coeff", v));
            }
        }
        for (const Real v : prob.ineq_rhs) {
            if (!is_finite(v)) {
                return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "cvar_milp ineq rhs", v));
            }
        }

        std::vector<Real> probs(s, 1.0 / static_cast<Real>(s));
        if (!prob.scenario_probs.empty()) {
            Real sum_p = 0.0;
            for (std::size_t i = 0; i < s; ++i) {
                if (!is_finite(prob.scenario_probs[i]) || prob.scenario_probs[i] < 0.0) {
                    return std::unexpected(
                        make_err(PlanErrorCode::NonFiniteInput, "cvar_milp prob", prob.scenario_probs[i]));
                }
                probs[i] = prob.scenario_probs[i];
                sum_p += probs[i];
            }
            if (std::abs(sum_p - 1.0) > 1e-6) {
                return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "cvar_milp prob sum", sum_p));
            }
        }

        // Normalize initial bounds for Binary/Integer variables.
        std::vector<Real> root_lb(prob.lower_bounds.begin(), prob.lower_bounds.end());
        std::vector<Real> root_ub(prob.upper_bounds.begin(), prob.upper_bounds.end());
        for (std::size_t i = 0; i < n; ++i) {
            if (prob.var_kinds[i] == CvarVarKind::Binary) {
                root_lb[i] = std::ceil(std::max(0.0, root_lb[i]) - 1e-12);
                root_ub[i] = std::floor(std::min(1.0, root_ub[i]) + 1e-12);
            } else if (prob.var_kinds[i] == CvarVarKind::Integer) {
                root_lb[i] = std::ceil(root_lb[i] - 1e-12);
                root_ub[i] = std::floor(root_ub[i] + 1e-12);
            }
            if (root_lb[i] > root_ub[i]) {
                return std::unexpected(
                    make_err(PlanErrorCode::HardConstraintViolation, "cvar_milp integer bounds", static_cast<Real>(i)));
            }
        }

        const std::uint32_t max_nodes = prob.max_bb_nodes == 0 ? 4096U : prob.max_bb_nodes;

        struct BbNode {
            Real upper_bound = std::numeric_limits<Real>::infinity();
            std::vector<Real> lb;
            std::vector<Real> ub;
            bool operator<(const BbNode& other) const noexcept {
                return upper_bound < other.upper_bound;
            }
        };

        std::priority_queue<BbNode> pq;
        pq.push(BbNode{.upper_bound=std::numeric_limits<Real>::infinity(), .lb=std::move(root_lb), .ub=std::move(root_ub)});

        bool has_incumbent = false;
        std::vector<Real> best_x(n, 0.0);
        CvarMilpSummary best_summary{};
        std::uint32_t nodes_explored = 0;

        while (!pq.empty() && nodes_explored < max_nodes) {
            BbNode node = pq.top();
            pq.pop();

            if (has_incumbent && node.upper_bound <= best_summary.risk_adjusted_objective + 1e-7) {
                continue;
            }

            ++nodes_explored;
            LpResult lp = solve_cvar_lp_relaxation(prob, probs, node.lb, node.ub);
            if (lp.status != LpStatus::Optimal) {
                continue;
            }
            if (has_incumbent && lp.objective <= best_summary.risk_adjusted_objective + 1e-7) {
                continue;
            }

            // Locate most-fractional integer/binary variable.
            std::size_t branch_var = n;
            Real best_frac_dist = -1.0;
            for (std::size_t i = 0; i < n; ++i) {
                if (prob.var_kinds[i] == CvarVarKind::Continuous) {
                    continue;
                }
                const Real frac = std::abs(lp.x[i] - std::round(lp.x[i]));
                if (frac > kIntTol) {
                    // Prefer binary variables first, then closest to 0.5.
                    const Real score =
                        (prob.var_kinds[i] == CvarVarKind::Binary ? 1.0 : 0.0) +
                        (0.5 - std::abs(frac - 0.5));
                    if (score > best_frac_dist) {
                        best_frac_dist = score;
                        branch_var = i;
                    }
                }
            }

            if (branch_var == n) {
                // Integer-feasible candidate: snap integer coordinates and run independent audit.
                std::vector<Real> cand_x = lp.x;
                for (std::size_t i = 0; i < n; ++i) {
                    if (prob.var_kinds[i] != CvarVarKind::Continuous) {
                        cand_x[i] = std::round(cand_x[i]);
                    }
                }
                CvarMilpSummary cand_summary{};
                if (audit_candidate_solution(prob, probs, cand_x, cand_summary)) {
                    if (!has_incumbent ||
                        cand_summary.risk_adjusted_objective > best_summary.risk_adjusted_objective) {
                        has_incumbent = true;
                        best_x = std::move(cand_x);
                        best_summary = cand_summary;
                    }
                }
                continue;
            }

            // Branch: left child x_j <= floor(x_j), right child x_j >= ceil(x_j).
            const Real floor_val = std::floor(lp.x[branch_var]);
            const Real ceil_val = std::ceil(lp.x[branch_var]);

            if (floor_val >= node.lb[branch_var] - 1e-12) {
                BbNode left{.upper_bound=lp.objective, .lb=node.lb, .ub=node.ub};
                left.ub[branch_var] = std::min(left.ub[branch_var], floor_val);
                pq.push(std::move(left));
            }
            if (ceil_val <= node.ub[branch_var] + 1e-12) {
                BbNode right{.upper_bound=lp.objective, .lb=std::move(node.lb), .ub=std::move(node.ub)};
                right.lb[branch_var] = std::max(right.lb[branch_var], ceil_val);
                pq.push(std::move(right));
            }
        }

        if (!has_incumbent) {
            return std::unexpected(
                make_err(PlanErrorCode::HardConstraintViolation, "cvar_milp infeasible", static_cast<Real>(nodes_explored)));
        }

        std::ranges::copy(best_x, out_x.begin());
        best_summary.nodes_explored = nodes_explored;
        best_summary.is_optimal = pq.empty();
        return best_summary;
    } catch (...) {
        return std::unexpected(make_err(PlanErrorCode::ArenaExhausted, "cvar_milp exception", 0.0));
    }
}

PlanResult<EvpiGateReport> eval_evpi_gate(
    std::span<const Real> utilities_row_major,
    std::size_t num_alternatives,
    std::size_t num_scenarios,
    Real proposed_info_cost) noexcept {
    if (num_alternatives == 0uz || num_scenarios == 0uz ||
        num_alternatives > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max()) ||
        num_alternatives > (std::numeric_limits<std::size_t>::max() / num_scenarios) ||
        utilities_row_major.size() != num_alternatives * num_scenarios) {
        return std::unexpected(
            make_err(PlanErrorCode::DimensionMismatch, "evpi dimension mismatch", static_cast<Real>(num_alternatives)));
    }
    if (!is_finite(proposed_info_cost) || proposed_info_cost < 0.0) {
        return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "evpi cost", proposed_info_cost));
    }

    const auto s_f = static_cast<Real>(num_scenarios);
    Real best_expected = -std::numeric_limits<Real>::infinity();
    std::uint32_t best_prior_alt = 0;

    for (std::size_t k = 0; k < num_alternatives; ++k) {
        Real sum = 0.0;
        for (std::size_t j = 0; j < num_scenarios; ++j) {
            const Real u = utilities_row_major[k * num_scenarios + j];
            if (!is_finite(u)) {
                return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "evpi utility", u));
            }
            sum += u;
        }
        const Real mean = sum / s_f;
        if (mean > best_expected) {
            best_expected = mean;
            best_prior_alt = static_cast<std::uint32_t>(k);
        }
    }

    Real sum_clairvoyant = 0.0;
    for (std::size_t j = 0; j < num_scenarios; ++j) {
        Real best_s = -std::numeric_limits<Real>::infinity();
        for (std::size_t k = 0; k < num_alternatives; ++k) {
            const Real u = utilities_row_major[k * num_scenarios + j];
            if (u > best_s) {
                best_s = u;
            }
        }
        sum_clairvoyant += best_s;
    }

    const Real ev_perfect = sum_clairvoyant / s_f;
    const Real evpi = std::max(0.0, ev_perfect - best_expected);
    return EvpiGateReport{
        .evpi = evpi,
        .expected_value_with_perfect_info = ev_perfect,
        .expected_value_without_info = best_expected,
        .best_prior_alternative = best_prior_alt,
        .proceed_to_evsi = (proposed_info_cost < evpi),
    };
}

PlanResult<void> generate_sobol_normals(
    std::size_t num_samples,
    std::size_t num_dims,
    std::uint64_t seed,
    std::span<Real> out_normals_row_major) noexcept {
    if (num_samples == 0uz || num_dims == 0uz ||
        num_samples > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max()) ||
        num_samples > (std::numeric_limits<std::size_t>::max() / num_dims) ||
        out_normals_row_major.size() != num_samples * num_dims) {
        return std::unexpected(
            make_err(PlanErrorCode::DimensionMismatch, "sobol dimension mismatch", static_cast<Real>(num_samples)));
    }
    ScrambledSobolGenerator gen(seed);
    for (std::size_t s = 0; s < num_samples; ++s) {
        for (std::size_t d = 0; d < num_dims; ++d) {
            const Real u = gen.point(static_cast<std::uint32_t>(s), d);
            out_normals_row_major[s * num_dims + d] = normsinv(u);
        }
    }
    return {};
}

PlanResult<std::uint32_t> rank_postures(
    std::span<const PostureCandidate> candidates,
    Real weight_gain,
    Real weight_downside,
    Real weight_diversification,
    std::span<RankedPosture> out_ranked) noexcept {
    const std::size_t k = candidates.size();
    if (k == 0uz || k > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max()) ||
        out_ranked.size() != k) {
        return std::unexpected(
            make_err(PlanErrorCode::DimensionMismatch, "rank_postures dimension", static_cast<Real>(k)));
    }
    if (!is_finite(weight_gain) || !is_finite(weight_downside) ||
        !is_finite(weight_diversification) ||
        weight_gain < 0.0 || weight_downside < 0.0 || weight_diversification < 0.0) {
        return std::unexpected(make_err(PlanErrorCode::NonFiniteInput, "rank_postures weight", weight_gain));
    }

    Real max_gain = 1e-9;
    Real max_downside = 1e-9;
    Real max_div = 1e-9;
    std::size_t feasible_count = 0;

    for (std::size_t i = 0; i < k; ++i) {
        const auto& c = candidates[i];
        if (!is_finite(c.expected_gain) || !is_finite(c.stress_downside) ||
            !is_finite(c.diversification_score)) {
            return std::unexpected(
                make_err(PlanErrorCode::NonFiniteInput, "rank_postures candidate", static_cast<Real>(i)));
        }
        if (c.feasible) {
            ++feasible_count;
            max_gain = std::max(max_gain, std::abs(c.expected_gain));
            max_downside = std::max(max_downside, std::abs(c.stress_downside));
            max_div = std::max(max_div, std::abs(c.diversification_score));
        }
    }

    if (feasible_count == 0) {
        return std::unexpected(make_err(PlanErrorCode::HardConstraintViolation, "no feasible postures", 0.0));
    }

    for (std::size_t i = 0; i < k; ++i) {
        const auto& c = candidates[i];
        const Real score = c.feasible
            ? (weight_gain * (c.expected_gain / max_gain) -
               weight_downside * (c.stress_downside / max_downside) +
               weight_diversification * (c.diversification_score / max_div))
            : -std::numeric_limits<Real>::infinity();
        out_ranked[i] = RankedPosture{
            .candidate_id = c.candidate_id,
            .composite_score = score,
            .rank = 0,
            .feasible = c.feasible,
        };
    }

    // Assign 1-based ranks (feasible sorted descending by composite_score; infeasible = 0).
    std::uint32_t recommended_idx = 0;
    Real best_score = -std::numeric_limits<Real>::infinity();
    for (std::size_t i = 0; i < k; ++i) {
        if (!out_ranked[i].feasible) {
            out_ranked[i].rank = 0;
            continue;
        }
        std::uint32_t rank = 1;
        for (std::size_t j = 0; j < k; ++j) {
            if (!out_ranked[j].feasible || j == i) {
                continue;
            }
            if (out_ranked[j].composite_score > out_ranked[i].composite_score + 1e-12 ||
                (std::abs(out_ranked[j].composite_score - out_ranked[i].composite_score) <= 1e-12 &&
                 out_ranked[j].candidate_id < out_ranked[i].candidate_id)) {
                ++rank;
            }
        }
        out_ranked[i].rank = rank;
        if (out_ranked[i].composite_score > best_score) {
            best_score = out_ranked[i].composite_score;
            recommended_idx = static_cast<std::uint32_t>(i);
        }
    }

    return recommended_idx;
}

}  // namespace gravity::plan
