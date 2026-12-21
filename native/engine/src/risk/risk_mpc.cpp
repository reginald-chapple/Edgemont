/// @file risk_mpc.cpp
/// @brief Implementation of Phase 5 coherent risk (`CVaR` via Rockafellar-Uryasev),
/// multi-objective selectors (Pareto, Chebyshev $L_\infty$, Keeney-Raiffa),
/// Value of Information (`EVPI`/`EVSI`), `PredDiagnostics` credibility gates,
/// sequential `CUSUM`/`Page-Hinkley` drift detectors, and receding-horizon MPC.
///
/// @details
/// Zero dynamic heap allocations occur anywhere in this translation unit.
#include "gravity/risk_mpc.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace gravity::plan {

// ============================================================================
// 1. Coherent Tail Risk: Rockafellar-Uryasev CVaR & VaR (§7.2)
// ============================================================================

PlanResult<Real> eval_rockafellar_uryasev_objective(
    std::span<const Real> losses,
    std::span<const Real> probs,
    Real alpha,
    Real eta) noexcept {
    if (losses.empty() || !std::isfinite(alpha) || alpha <= 0.0 || alpha >= 1.0 ||
        !std::isfinite(eta)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Rockafellar-Uryasev requires non-empty losses, alpha in (0, 1), and finite eta",
            .diagnostic_value=alpha,
        });
    }
    const bool weighted = !probs.empty();
    if (weighted && probs.size() != losses.size()) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="probs length must match losses length when provided",
            .diagnostic_value=static_cast<Real>(probs.size()),
        });
    }

    const Real uniform_p = 1.0 / static_cast<Real>(losses.size());
    Real tail_expectation = 0.0;
    for (std::size_t i = 0; i < losses.size(); ++i) {
        if (!std::isfinite(losses[i])) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Loss vector contains non-finite value",
                .diagnostic_value=losses[i],
            });
        }
        const Real p = weighted ? probs[i] : uniform_p;
        if (!std::isfinite(p) || p < 0.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Probability weight must be finite and non-negative",
                .diagnostic_value=p,
            });
        }
        const Real excess = losses[i] - eta;
        if (excess > 0.0) {
            tail_expectation += p * excess;
        }
    }
    return eta + tail_expectation / (1.0 - alpha);
}

PlanResult<RiskSummary> eval_var_cvar(
    std::span<const Real> losses,
    std::span<const Real> probs,
    Real alpha,
    ScratchArena scratch) noexcept {
    const std::size_t n = losses.size();
    if (n == 0U || !std::isfinite(alpha) || alpha <= 0.0 || alpha >= 1.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="eval_var_cvar requires non-empty losses and alpha in (0, 1)",
            .diagnostic_value=alpha,
        });
    }
    const bool weighted = !probs.empty();
    if (weighted && probs.size() != n) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="probs length must match losses length",
            .diagnostic_value=static_cast<Real>(probs.size()),
        });
    }

    struct WeightedLoss {
        Real loss;
        Real prob;
    };
    auto pairs_res = scratch.allocate<WeightedLoss>(n);
    if (!pairs_res) {
        return std::unexpected(pairs_res.error());
    }
    auto pairs = *pairs_res;

    const Real uniform_p = 1.0 / static_cast<Real>(n);
    Real prob_sum = 0.0;
    Real mean_loss = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        const Real l = losses[i];
        const Real p = weighted ? probs[i] : uniform_p;
        if (!std::isfinite(l) || !std::isfinite(p) || p < 0.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="eval_var_cvar received invalid loss or probability",
                .diagnostic_value=l,
            });
        }
        pairs[i] = WeightedLoss{.loss=l, .prob=p};
        prob_sum += p;
        mean_loss += p * l;
    }
    if (std::abs(prob_sum - 1.0) > 1e-6) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::HardConstraintViolation,
            .context="Scenario probabilities must sum to 1.0",
            .diagnostic_value=prob_sum,
        });
    }

    std::ranges::sort(pairs, [](const WeightedLoss& a, const WeightedLoss& b) noexcept {
        return a.loss < b.loss;
    });

    // The exact Rockafellar-Uryasev minimizer eta* is the alpha-quantile VaR_alpha:
    // smallest L_(k) where cumulative probability reaches >= alpha.
    Real cdf = 0.0;
    Real var_alpha = pairs[n - 1U].loss;
    for (std::size_t i = 0; i < n; ++i) {
        cdf += pairs[i].prob;
        if (cdf >= alpha - 1e-15) {
            var_alpha = pairs[i].loss;
            break;
        }
    }

    // Evaluate F_alpha(eta*) directly to guarantee exact Rockafellar-Uryasev consistency.
    Real tail_excess = 0.0;
    for (std::size_t i = 0; i < n; ++i) {
        if (pairs[i].loss > var_alpha) {
            tail_excess += pairs[i].prob * (pairs[i].loss - var_alpha);
        }
    }
    const Real cvar_alpha = var_alpha + tail_excess / (1.0 - alpha);

    return RiskSummary{.alpha=alpha, .var=var_alpha, .cvar=cvar_alpha, .mean_loss=mean_loss};
}

// ============================================================================
// 2. Multi-Objective Selectors: Pareto, Chebyshev, Keeney-Raiffa (§7.1)
// ============================================================================

bool pareto_dominates_min(
    std::span<const Real> a,
    std::span<const Real> b,
    Real tol) noexcept {
    if (a.size() != b.size() || a.empty()) {
        return false;
    }
    bool strictly_better = false;
    for (std::size_t j = 0; j < a.size(); ++j) {
        if (a[j] > b[j] + tol) {
            return false;
        }
        if (a[j] < b[j] - tol) {
            strictly_better = true;
        }
    }
    return strictly_better;
}

PlanResult<std::uint32_t> filter_pareto_nondominated(
    std::span<const Real> objectives_row_major,
    std::size_t num_candidates,
    std::size_t num_objectives,
    std::span<std::uint8_t> out_is_nondominated) noexcept {
    if (num_candidates == 0uz || num_objectives == 0uz ||
        num_candidates > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max()) ||
        num_candidates > (std::numeric_limits<std::size_t>::max() / num_objectives) ||
        objectives_row_major.size() != num_candidates * num_objectives ||
        out_is_nondominated.size() < num_candidates) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="filter_pareto_nondominated invalid matrix or output dimensions",
            .diagnostic_value=static_cast<Real>(num_candidates),
        });
    }
    for (Real v : objectives_row_major) {
        if (!std::isfinite(v)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Objective matrix contains non-finite value",
                .diagnostic_value=v,
            });
        }
    }

    std::uint32_t frontier_count = 0U;
    for (std::size_t i = 0; i < num_candidates; ++i) {
        const auto row_i = objectives_row_major.subspan(i * num_objectives, num_objectives);
        bool dominated = false;
        for (std::size_t k = 0; k < num_candidates; ++k) {
            if (i == k) {
                continue;
            }
            const auto row_k = objectives_row_major.subspan(k * num_objectives, num_objectives);
            if (pareto_dominates_min(row_k, row_i)) {
                dominated = true;
                break;
            }
        }
        out_is_nondominated[i] = dominated ? 0U : 1U;
        if (!dominated) {
            ++frontier_count;
        }
    }
    return frontier_count;
}

PlanResult<Real> eval_augmented_chebyshev(
    std::span<const Real> objectives,
    std::span<const Real> utopia,
    std::span<const Real> weights,
    Real rho) noexcept {
    const std::size_t d = objectives.size();
    if (d == 0U || utopia.size() != d || weights.size() != d || !std::isfinite(rho) || rho < 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="eval_augmented_chebyshev invalid dimensions or rho",
            .diagnostic_value=rho,
        });
    }
    Real max_term = -std::numeric_limits<Real>::infinity();
    Real sum_term = 0.0;
    for (std::size_t j = 0; j < d; ++j) {
        if (!std::isfinite(objectives[j]) || !std::isfinite(utopia[j]) ||
            !std::isfinite(weights[j]) || weights[j] < 0.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Chebyshev inputs must be finite with non-negative weights",
                .diagnostic_value=weights[j],
            });
        }
        const Real term = weights[j] * (objectives[j] - utopia[j]);
        if (term > max_term) {
            max_term = term;
        }
        sum_term += term;
    }
    return max_term + rho * sum_term;
}

PlanResult<Real> solve_keeney_raiffa_k(std::span<const Real> k_weights) noexcept {
    const std::size_t n = k_weights.size();
    if (n == 0U) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="solve_keeney_raiffa_k requires at least 1 weight",
            .diagnostic_value=0.0,
        });
    }
    Real sum_k = 0.0;
    for (Real ki : k_weights) {
        if (!std::isfinite(ki) || ki <= 0.0 || ki >= 1.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Keeney-Raiffa scaling weights k_i must lie strictly in (0, 1)",
                .diagnostic_value=ki,
            });
        }
        sum_k += ki;
    }

    // Additive case: sum(k_i) == 1 (or single attribute n == 1 -> unique root K = 0).
    if (n < 2U || std::abs(sum_k - 1.0) <= 1e-12) {
        return 0.0;
    }

    auto g = [&](Real k_scale) noexcept -> Real {
        Real prod = 1.0;
        for (const Real ki : k_weights) {
            prod *= (1.0 + k_scale * ki);
        }
        return prod - (1.0 + k_scale);
    };

    Real lo = 0.0;
    Real hi = 0.0;
    if (sum_k > 1.0) {
        // Unique root in (-1, 0): g(-1+) > 0, g(0-) < 0.
        lo = -1.0 + 1e-14;
        hi = -1e-14;
        for (int iter = 0; iter < 120; ++iter) {
            const Real mid = 0.5 * (lo + hi);
            if (g(mid) > 0.0) {
                lo = mid;
            } else {
                hi = mid;
            }
            if ((hi - lo) <= 1e-15 * std::max(1.0, std::abs(mid))) {
                break;
            }
        }
        return 0.5 * (lo + hi);
    }

    // sum_k < 1 and n >= 2: unique root in (0, +inf): g(0+) < 0, g(+inf) > 0.
    lo = 1e-14;
    hi = 1.0;
    for (int expand = 0; expand < 100 && g(hi) <= 0.0; ++expand) {
        lo = hi;
        hi *= 2.0;
    }
    for (int iter = 0; iter < 120; ++iter) {
        const Real mid = 0.5 * (lo + hi);
        if (g(mid) < 0.0) {
            lo = mid;
        } else {
            hi = mid;
        }
        if ((hi - lo) <= 1e-15 * std::max(1.0, std::abs(mid))) {
            break;
        }
    }
    return 0.5 * (lo + hi);
}

PlanResult<Real> eval_keeney_raiffa_utility(
    std::span<const Real> k_weights,
    Real k_scale,
    std::span<const Real> single_attr_utils) noexcept {
    const std::size_t n = k_weights.size();
    if (n == 0uz || single_attr_utils.size() != n || !std::isfinite(k_scale) || k_scale <= -1.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="eval_keeney_raiffa_utility invalid weights, utilities, or k_scale <= -1",
            .diagnostic_value=k_scale,
        });
    }
    if (std::abs(k_scale) <= 1e-12) {
        Real u = 0.0;
        for (std::size_t i = 0uz; i < n; ++i) {
            u += k_weights[i] * single_attr_utils[i];
        }
        return u;
    }
    Real prod = 1.0;
    for (std::size_t i = 0uz; i < n; ++i) {
        if (!std::isfinite(single_attr_utils[i])) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Single-attribute utility must be finite",
                .diagnostic_value=single_attr_utils[i],
            });
        }
        prod *= (1.0 + k_scale * k_weights[i] * single_attr_utils[i]);
    }
    return (prod - 1.0) / k_scale;
}

// ============================================================================
// 3. Value of Information: EVPI & EVSI (§4.4)
// ============================================================================

PlanResult<VoiResult> eval_voi_discrete(
    std::span<const Real> prior_probs,
    std::span<const Real> payoffs_row_major,
    std::size_t num_actions,
    std::size_t num_states,
    std::span<const Real> likelihoods_row_major,
    std::size_t num_signals) noexcept {
    if (num_actions == 0uz || num_states == 0uz || num_signals == 0uz ||
        num_actions > (std::numeric_limits<std::size_t>::max() / num_states) ||
        num_states > (std::numeric_limits<std::size_t>::max() / num_signals) ||
        prior_probs.size() != num_states ||
        payoffs_row_major.size() != num_actions * num_states ||
        likelihoods_row_major.size() != num_states * num_signals) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="eval_voi_discrete matrix dimensions mismatch",
            .diagnostic_value=static_cast<Real>(num_states),
        });
    }

    // 1. Prior optimal expected value: max_a sum_s P(s) * U(a, s).
    Real prior_val = -std::numeric_limits<Real>::infinity();
    for (std::size_t a = 0; a < num_actions; ++a) {
        Real ev = 0.0;
        for (std::size_t s = 0; s < num_states; ++s) {
            ev += prior_probs[s] * payoffs_row_major[a * num_states + s];
        }
        if (ev > prior_val) {
            prior_val = ev;
        }
    }

    // 2. Expected value with perfect information: sum_s P(s) * max_a U(a, s).
    Real perfect_val = 0.0;
    for (std::size_t s = 0; s < num_states; ++s) {
        Real best_a = -std::numeric_limits<Real>::infinity();
        for (std::size_t a = 0; a < num_actions; ++a) {
            const Real u = payoffs_row_major[a * num_states + s];
            if (u > best_a) {
                best_a = u;
            }
        }
        perfect_val += prior_probs[s] * best_a;
    }

    // 3. Expected value with sample information: sum_m max_a sum_s P(s) * P(m|s) * U(a, s).
    Real sample_val = 0.0;
    for (std::size_t m = 0; m < num_signals; ++m) {
        Real best_joint = -std::numeric_limits<Real>::infinity();
        for (std::size_t a = 0; a < num_actions; ++a) {
            Real joint_ev = 0.0;
            for (std::size_t s = 0; s < num_states; ++s) {
                joint_ev += prior_probs[s] * likelihoods_row_major[s * num_signals + m] *
                            payoffs_row_major[a * num_states + s];
            }
            if (joint_ev > best_joint) {
                best_joint = joint_ev;
            }
        }
        sample_val += best_joint;
    }

    const Real evpi = std::max(0.0, perfect_val - prior_val);
    const Real evsi = std::clamp(sample_val - prior_val, 0.0, evpi);
    return VoiResult{.prior_value=prior_val, .perfect_info_value=perfect_val, .sample_info_value=sample_val, .evpi=evpi, .evsi=evsi};
}

// ============================================================================
// 4. Simulation Credibility Gates (`PredDiagnostics` & CRPS)
// ============================================================================

PlanResult<void> audit_pred_diagnostics(const PredDiagnostics& diag) noexcept {
    if (!std::isfinite(diag.split_rhat) || !std::isfinite(diag.bulk_ess) ||
        !std::isfinite(diag.tail_ess) || !std::isfinite(diag.psis_khat) ||
        !std::isfinite(diag.crps)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="PredDiagnostics contains non-finite metric",
            .diagnostic_value=diag.split_rhat,
        });
    }
    if (diag.split_rhat > 1.01) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::UnverifiedSimulationDiagnostics,
            .context="Vehtari folded split-Rhat exceeds 1.01 gate",
            .diagnostic_value=diag.split_rhat,
        });
    }
    if (diag.bulk_ess < 400.0 || diag.tail_ess < 400.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::UnverifiedSimulationDiagnostics,
            .context="Bulk or Tail ESS below 400 gate",
            .diagnostic_value=std::min(diag.bulk_ess, diag.tail_ess),
        });
    }
    if (diag.psis_khat > 0.70) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::UnverifiedSimulationDiagnostics,
            .context="PSIS Pareto k-hat exceeds 0.70 reliability gate",
            .diagnostic_value=diag.psis_khat,
        });
    }
    return {};
}

PlanResult<Real> eval_crps_empirical(
    std::span<const Real> samples,
    Real obs,
    ScratchArena scratch) noexcept {
    const std::size_t m = samples.size();
    if (m == 0U || !std::isfinite(obs)) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="eval_crps_empirical requires non-empty samples and finite obs",
            .diagnostic_value=obs,
        });
    }
    auto sorted_res = scratch.allocate<Real>(m);
    if (!sorted_res) {
        return std::unexpected(sorted_res.error());
    }
    auto sorted = *sorted_res;
    for (std::size_t i = 0; i < m; ++i) {
        if (!std::isfinite(samples[i])) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="CRPS sample is non-finite",
                .diagnostic_value=samples[i],
            });
        }
        sorted[i] = samples[i];
    }
    std::ranges::sort(sorted);

    // O(M log M) exact formula: CRPS = (1/M) sum |x_i - y| - (1/(2 M^2)) sum_{i,j} |x_i - x_j|
    // where sum_{i,j} |x_i - x_j| = 2 * sum_{i=0}^{M-1} (2i - M + 1) * x_(i).
    Real abs_err_sum = 0.0;
    Real spread_sum = 0.0;
    const auto dm = static_cast<Real>(m);
    for (std::size_t i = 0; i < m; ++i) {
        abs_err_sum += std::abs(sorted[i] - obs);
        spread_sum += (2.0 * static_cast<Real>(i) - dm + 1.0) * sorted[i];
    }
    const Real crps = (abs_err_sum / dm) - (spread_sum / (dm * dm));
    return std::max(0.0, crps);
}

// ============================================================================
// 5. Sequential Drift Detectors & Receding-Horizon MPC (§9.3)
// ============================================================================

PlanResult<DriftStatus> eval_cusum_drift(
    std::span<const Real> observations,
    Real target_mean,
    Real k_slack,
    Real h_threshold) noexcept {
    if (!std::isfinite(target_mean) || !std::isfinite(k_slack) || !std::isfinite(h_threshold) ||
        k_slack < 0.0 || h_threshold <= 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="CUSUM requires finite target_mean, k_slack >= 0, and h_threshold > 0",
            .diagnostic_value=h_threshold,
        });
    }
    Real g_pos = 0.0;
    Real g_neg = 0.0;
    std::int32_t alarm_idx = -1;

    for (std::size_t i = 0; i < observations.size(); ++i) {
        if (!std::isfinite(observations[i])) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="CUSUM observation is non-finite",
                .diagnostic_value=observations[i],
            });
        }
        const Real r = observations[i] - target_mean;
        g_pos = std::max(0.0, g_pos + r - k_slack);
        g_neg = std::max(0.0, g_neg - r - k_slack);
        if (alarm_idx < 0 && (g_pos >= h_threshold || g_neg >= h_threshold)) {
            alarm_idx = std::in_range<std::int32_t>(i)
                            ? static_cast<std::int32_t>(i)
                            : std::numeric_limits<std::int32_t>::max();
        }
    }
    return DriftStatus{.upper_stat=g_pos, .lower_stat=g_neg, .alarm_index=alarm_idx, .alarm_triggered=alarm_idx >= 0};
}

PlanResult<DriftStatus> eval_page_hinkley_drift(
    std::span<const Real> observations,
    Real delta,
    Real lambda_threshold) noexcept {
    if (!std::isfinite(delta) || !std::isfinite(lambda_threshold) ||
        delta < 0.0 || lambda_threshold <= 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Page-Hinkley requires delta >= 0 and lambda_threshold > 0",
            .diagnostic_value=lambda_threshold,
        });
    }
    Real running_mean = 0.0;
    Real cum_sum = 0.0;
    Real min_cum = 0.0;
    Real max_ph = 0.0;
    std::int32_t alarm_idx = -1;

    for (std::size_t i = 0; i < observations.size(); ++i) {
        const Real x = observations[i];
        if (!std::isfinite(x)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="Page-Hinkley observation is non-finite",
                .diagnostic_value=x,
            });
        }
        running_mean += (x - running_mean) / static_cast<Real>(i + 1U);
        cum_sum += (x - running_mean - delta);
        if (cum_sum < min_cum) {
            min_cum = cum_sum;
        }
        const Real ph = cum_sum - min_cum;
        if (ph > max_ph) {
            max_ph = ph;
        }
        if (alarm_idx < 0 && ph >= lambda_threshold) {
            alarm_idx = std::in_range<std::int32_t>(i)
                            ? static_cast<std::int32_t>(i)
                            : std::numeric_limits<std::int32_t>::max();
        }
    }
    return DriftStatus{.upper_stat=max_ph, .lower_stat=0.0, .alarm_index=alarm_idx, .alarm_triggered=alarm_idx >= 0};
}

PlanResult<ExecutedAction<Real>> commit_mpc_first_step(
    const ApprovedDecision<MpcStepProposal>& approved,
    PlanRevisionDag& dag,
    std::uint32_t trigger_code,
    std::uint64_t execution_epoch) noexcept {
    // Append-only revision lineage: historical baselines are NEVER overwritten (TEST_MAP A1).
    const auto node_res = dag.append(
        approved.value.proposed_assumptions_hash,
        trigger_code);
    if (!node_res) {
        return std::unexpected(node_res.error());
    }
    // Receding-horizon principle: execute ONLY the first-step action x_t*.
    const ApprovedDecision<Real> first_step_decision{
        .value = approved.value.first_step_action,
        .approval_epoch = approved.approval_epoch,
    };
    return commit_for_execution(first_step_decision, execution_epoch);
}

}  // namespace gravity::plan
