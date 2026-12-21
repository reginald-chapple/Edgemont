/// @file planner_ffi.cpp
/// @brief `extern "C"` ABI implementation bridging `planner_ffi.h` into
/// `gravity::plan` with zero exceptions and zero dynamic heap allocations.

#include "planner_ffi.h"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>

#include "gravity/cvar_milp.hpp"
#include "gravity/plan_core.hpp"
#include "gravity/resource.hpp"
#include "gravity/risk_mpc.hpp"
#include "gravity/scheduling.hpp"

namespace {

using gravity::plan::EfficiencyNetValueRecord;
using gravity::plan::PlanErrorCode;
using gravity::plan::Real;

[[nodiscard]] constexpr int32_t to_ffi_status(PlanErrorCode code) noexcept {
    return static_cast<int32_t>(code);
}

/// @brief Converts caller-owned `gravity_schedule_edge_t` spans into internal
/// `ScheduleEdge` spans inside `scratch` with zero heap allocation.
[[nodiscard]] gravity::plan::PlanResult<std::span<gravity::plan::ScheduleEdge>>
convert_ffi_edges(const gravity_schedule_edge_t* edges,
                  size_t num_edges,
                  gravity::plan::ScratchArena& scratch) noexcept {
    if (num_edges == 0U) {
        return std::span<gravity::plan::ScheduleEdge>{};
    }
    if (edges == nullptr) {
        return std::unexpected(gravity::plan::PlanError{
            PlanErrorCode::NullPointerArgument,
            "edges pointer is null while num_edges > 0",
            static_cast<Real>(num_edges),
        });
    }
    auto buf_res = scratch.allocate<gravity::plan::ScheduleEdge>(num_edges);
    if (!buf_res) {
        return std::unexpected(buf_res.error());
    }
    auto out = *buf_res;
    for (size_t i = 0; i < num_edges; ++i) {
        if (edges[i].type > 3U) {
            return std::unexpected(gravity::plan::PlanError{
                PlanErrorCode::DimensionMismatch,
                "ScheduleEdge type must be 0..3",
                static_cast<Real>(edges[i].type),
            });
        }
        out[i].from = edges[i].from;
        out[i].to = edges[i].to;
        out[i].lag = edges[i].lag;
        out[i].type = static_cast<gravity::plan::DepType>(edges[i].type);
    }
    return out;
}

}  // namespace

extern "C" {

uint32_t gravity_plan_abi_version(void) {
    return GRAVITY_PLANNER_ABI_VERSION;
}

int32_t gravity_plan_validate_box_constraints(
    const double* x,
    const double* lower,
    const double* upper,
    size_t n,
    double tol,
    gravity_feasibility_report_t* out_report) {
    if (out_report == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    if (n > 0 && (x == nullptr || lower == nullptr || upper == nullptr)) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    if (!std::isfinite(tol) || tol < 0.0) {
        return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
    }

    const auto res = gravity::plan::check_box_and_finite(
        std::span<const Real>(x, n),
        std::span<const Real>(lower, n),
        std::span<const Real>(upper, n),
        tol);
    if (!res.has_value()) {
        return to_ffi_status(res.error().code);
    }

    const auto& r = res.value();
    out_report->is_feasible = r.is_feasible ? 1 : 0;
    out_report->non_finite_detected = r.non_finite_detected ? 1 : 0;
    out_report->max_violation = r.max_violation;
    out_report->failing_index = r.failing_index;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_validate_comparison_k(size_t num_alternatives) {
    const auto res = gravity::plan::validate_comparison_cardinality(num_alternatives);
    if (!res.has_value()) {
        return to_ffi_status(res.error().code);
    }
    return GRAVITY_PLAN_OK;
}

uint64_t gravity_plan_fnv1a64(const uint8_t* data, size_t len) {
    if (data == nullptr || len == 0) {
        return gravity::plan::fnv1a_64(std::span<const std::byte>{});
    }
    return gravity::plan::fnv1a_64(
        std::span<const std::byte>(reinterpret_cast<const std::byte*>(data), len));
}

int32_t gravity_plan_eval_efficiency_vs_net_value(
    const double* expected_yield,
    const double* total_cost,
    size_t k,
    double output_price,
    gravity_efficiency_record_t* out_records) {
    if (k == 0) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (expected_yield == nullptr || total_cost == nullptr || out_records == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    // Evaluate element-by-element directly into caller-owned out_records with
    // zero intermediate heap or fixed stack-size limits.
    if (!std::isfinite(output_price) || output_price < 0.0) {
        return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
    }

    for (size_t i = 0; i < k; ++i) {
        EfficiencyNetValueRecord rec{};
        const auto res = gravity::plan::eval_efficiency_and_net_value(
            std::span<const Real>(&expected_yield[i], 1),
            std::span<const Real>(&total_cost[i], 1),
            output_price,
            std::span<EfficiencyNetValueRecord>(&rec, 1));
        if (!res.has_value()) {
            return to_ffi_status(res.error().code);
        }
        out_records[i].total_cost = rec.total_cost;
        out_records[i].gross_value = rec.gross_value;
        out_records[i].efficiency_ratio = rec.efficiency_ratio;
        out_records[i].net_value = rec.net_value;
    }
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_solve_cpm(
    uint32_t num_activities,
    const gravity_schedule_edge_t* edges,
    size_t num_edges,
    const double* durations,
    double* out_es,
    double* out_ef,
    double* out_ls,
    double* out_lf,
    double* out_total_float,
    uint8_t* out_is_critical,
    double* out_makespan,
    uint32_t* out_cycle_nodes,
    uint32_t* out_cycle_count,
    uint8_t* scratch_buf,
    size_t scratch_bytes) {
    if (num_activities == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (durations == nullptr || out_es == nullptr || out_ef == nullptr ||
        out_ls == nullptr || out_lf == nullptr || out_total_float == nullptr ||
        out_is_critical == nullptr || out_makespan == nullptr || scratch_buf == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    gravity::plan::ScratchArena arena{
        std::span<std::byte>(reinterpret_cast<std::byte*>(scratch_buf), scratch_bytes)};
    auto conv = convert_ffi_edges(edges, num_edges, arena);
    if (!conv) {
        return to_ffi_status(conv.error().code);
    }

    auto net_res = gravity::plan::build_schedule_network(num_activities, *conv, arena);
    if (!net_res) {
        return to_ffi_status(net_res.error().code);
    }

    gravity::plan::CpmOutput cpm_out{};
    cpm_out.es = std::span<Real>(out_es, num_activities);
    cpm_out.ef = std::span<Real>(out_ef, num_activities);
    cpm_out.ls = std::span<Real>(out_ls, num_activities);
    cpm_out.lf = std::span<Real>(out_lf, num_activities);
    cpm_out.total_float = std::span<Real>(out_total_float, num_activities);
    cpm_out.is_critical = std::span<std::uint8_t>(out_is_critical, num_activities);

    const std::span<std::uint32_t> cycle_span =
        out_cycle_nodes != nullptr ? std::span<std::uint32_t>(out_cycle_nodes, num_activities)
                                   : std::span<std::uint32_t>{};

    const auto res = gravity::plan::solve_cpm(
        *net_res,
        std::span<const Real>(durations, num_activities),
        cpm_out,
        cycle_span,
        arena);
    if (out_cycle_count != nullptr) {
        *out_cycle_count = cpm_out.cycle_count;
    }
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    *out_makespan = cpm_out.makespan;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_simulate_qmc_pert(
    uint32_t num_activities,
    const gravity_schedule_edge_t* edges,
    size_t num_edges,
    const gravity_pert_estimate_t* estimates,
    uint32_t log2_samples,
    uint64_t seed,
    double* out_criticality_index,
    gravity_qmc_pert_summary_t* out_summary,
    uint8_t* scratch_buf,
    size_t scratch_bytes) {
    if (num_activities == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (estimates == nullptr || out_criticality_index == nullptr || out_summary == nullptr ||
        scratch_buf == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    gravity::plan::ScratchArena arena{
        std::span<std::byte>(reinterpret_cast<std::byte*>(scratch_buf), scratch_bytes)};
    auto conv = convert_ffi_edges(edges, num_edges, arena);
    if (!conv) {
        return to_ffi_status(conv.error().code);
    }
    auto net_res = gravity::plan::build_schedule_network(num_activities, *conv, arena);
    if (!net_res) {
        return to_ffi_status(net_res.error().code);
    }

    auto est_res = arena.allocate<gravity::plan::PertEstimate>(num_activities);
    if (!est_res) {
        return to_ffi_status(est_res.error().code);
    }
    auto est_span = *est_res;
    for (uint32_t i = 0; i < num_activities; ++i) {
        est_span[i].optimistic = estimates[i].optimistic;
        est_span[i].likely = estimates[i].likely;
        est_span[i].pessimistic = estimates[i].pessimistic;
    }

    gravity::plan::QmcPertConfig cfg{};
    cfg.log2_samples = log2_samples;
    cfg.seed = seed;

    const auto sim_res = gravity::plan::simulate_qmc_pert(
        *net_res,
        est_span,
        cfg,
        std::span<Real>(out_criticality_index, num_activities),
        arena);
    if (!sim_res) {
        return to_ffi_status(sim_res.error().code);
    }

    out_summary->pert_deterministic_makespan = sim_res->pert_deterministic_makespan;
    out_summary->mean_makespan = sim_res->mean_makespan;
    out_summary->var_makespan = sim_res->var_makespan;
    out_summary->merge_bias = sim_res->merge_bias;
    out_summary->p50 = sim_res->p50;
    out_summary->p80 = sim_res->p80;
    out_summary->p95 = sim_res->p95;
    out_summary->num_samples = sim_res->num_samples;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_solve_rcpsp(
    uint32_t num_activities,
    const gravity_schedule_edge_t* edges,
    size_t num_edges,
    const uint32_t* durations,
    uint32_t num_resources,
    const uint32_t* capacities,
    const uint32_t* demands,
    uint8_t scheme,
    uint32_t max_horizon,
    uint32_t* out_start_times,
    uint32_t* out_finish_times,
    uint32_t* out_makespan,
    uint8_t* scratch_buf,
    size_t scratch_bytes) {
    if (num_activities == 0U || scheme > 1U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (durations == nullptr || out_start_times == nullptr || out_finish_times == nullptr ||
        out_makespan == nullptr || scratch_buf == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    if (num_resources > 0U && (capacities == nullptr || demands == nullptr)) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    gravity::plan::ScratchArena arena{
        std::span<std::byte>(reinterpret_cast<std::byte*>(scratch_buf), scratch_bytes)};
    auto conv = convert_ffi_edges(edges, num_edges, arena);
    if (!conv) {
        return to_ffi_status(conv.error().code);
    }
    auto net_res = gravity::plan::build_schedule_network(num_activities, *conv, arena);
    if (!net_res) {
        return to_ffi_status(net_res.error().code);
    }

    gravity::plan::RcpspProblem prob{};
    prob.network = *net_res;
    prob.durations = std::span<const std::uint32_t>(durations, num_activities);
    prob.num_resources = num_resources;
    prob.capacities = num_resources > 0U ? std::span<const std::uint32_t>(capacities, num_resources)
                                         : std::span<const std::uint32_t>{};
    prob.demands =
        num_resources > 0U
            ? std::span<const std::uint32_t>(
                  demands, static_cast<std::size_t>(num_activities) * num_resources)
            : std::span<const std::uint32_t>{};
    prob.max_horizon = max_horizon;

    const auto solve_res = gravity::plan::solve_rcpsp(
        prob,
        static_cast<gravity::plan::RcpspScheme>(scheme),
        std::span<std::uint32_t>(out_start_times, num_activities),
        std::span<std::uint32_t>(out_finish_times, num_activities),
        arena);
    if (!solve_res) {
        return to_ffi_status(solve_res.error().code);
    }
    *out_makespan = solve_res->makespan;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_rank_schedules(
    const gravity_schedule_candidate_t* candidates,
    size_t num_candidates,
    double weight_p80,
    double weight_p95,
    double weight_cost,
    gravity_ranked_schedule_t* out_ranked) {
    if (num_candidates < 2U) {
        return GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES;
    }
    if (candidates == nullptr || out_ranked == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    if (!std::isfinite(weight_p80) || !std::isfinite(weight_p95) || !std::isfinite(weight_cost) ||
        weight_p80 < 0.0 || weight_p95 < 0.0 || weight_cost < 0.0) {
        return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
    }

    // Score directly into caller-owned out_ranked with zero heap allocations.
    for (size_t i = 0; i < num_candidates; ++i) {
        const auto& c = candidates[i];
        if (!std::isfinite(c.p50) || !std::isfinite(c.p80) || !std::isfinite(c.p95) ||
            !std::isfinite(c.mean_makespan) || !std::isfinite(c.total_cost)) {
            return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
        }
        out_ranked[i].candidate_id = c.candidate_id;
        out_ranked[i].composite_score =
            weight_p80 * c.p80 + weight_p95 * c.p95 + weight_cost * c.total_cost;
        out_ranked[i].feasible = c.feasible != 0 ? 1 : 0;
        out_ranked[i].rank = 0U;
    }

    std::sort(out_ranked, out_ranked + num_candidates,
              [](const gravity_ranked_schedule_t& a, const gravity_ranked_schedule_t& b) noexcept {
                  if (a.feasible != b.feasible) {
                      return a.feasible > b.feasible;
                  }
                  if (a.composite_score != b.composite_score) {
                      return a.composite_score < b.composite_score;
                  }
                  return a.candidate_id < b.candidate_id;
              });

    for (size_t i = 0; i < num_candidates; ++i) {
        out_ranked[i].rank = static_cast<uint32_t>(i + 1U);
    }
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_project_box_budget(
    const double* x_raw,
    const double* lower,
    const double* upper,
    const double* cost,
    size_t n,
    double budget,
    uint8_t mode,
    double* out_x,
    gravity_projection_result_t* out_result) {
    if (n == 0U || mode > 1U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (x_raw == nullptr || lower == nullptr || upper == nullptr || cost == nullptr ||
        out_x == nullptr || out_result == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    const auto x_s = std::span<const Real>(x_raw, n);
    const auto lo_s = std::span<const Real>(lower, n);
    const auto hi_s = std::span<const Real>(upper, n);
    const auto c_s = std::span<const Real>(cost, n);
    const auto out_s = std::span<Real>(out_x, n);

    const auto res = (mode == 0U)
                         ? gravity::plan::project_baseline_excess_scaling(x_s, lo_s, hi_s, c_s,
                                                                          budget, out_s)
                         : gravity::plan::project_euclidean_box_budget(x_s, lo_s, hi_s, c_s, budget,
                                                                       out_s);
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    out_result->total_spend = res->total_spend;
    out_result->multiplier = res->multiplier;
    out_result->budget_bound = res->budget_bound ? 1 : 0;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_eval_sfa(
    double sigma_v,
    double sigma_u,
    double mu,
    const double* eps,
    size_t n,
    gravity_sfa_record_t* out_records) {
    if (n == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (eps == nullptr || out_records == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    const gravity::plan::SfaParams params{sigma_v, sigma_u, mu};
    for (size_t i = 0; i < n; ++i) {
        const auto res = gravity::plan::eval_sfa_efficiency(params, eps[i]);
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        out_records[i].jlms = res->jlms;
        out_records[i].plugin_te = res->plugin_te;
        out_records[i].battese_coelli = res->battese_coelli;
    }
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_fit_gamma_glm(
    const double* x_row_major,
    size_t n_rows,
    size_t n_cols,
    const double* y,
    double* out_beta,
    uint32_t* out_iterations,
    int32_t* out_converged,
    uint8_t* scratch_buf,
    size_t scratch_bytes) {
    if (n_rows == 0U || n_cols == 0U || n_rows < n_cols) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (x_row_major == nullptr || y == nullptr || out_beta == nullptr || scratch_buf == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    gravity::plan::ScratchArena arena{
        std::span<std::byte>(reinterpret_cast<std::byte*>(scratch_buf), scratch_bytes)};
    const auto res = gravity::plan::fit_gamma_glm_irls_qr(
        std::span<const Real>(x_row_major, n_rows * n_cols),
        n_rows,
        n_cols,
        std::span<const Real>(y, n_rows),
        std::span<Real>(out_beta, n_cols),
        arena);
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    if (out_iterations != nullptr) {
        *out_iterations = res->iterations;
    }
    if (out_converged != nullptr) {
        *out_converged = res->converged ? 1 : 0;
    }
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_eval_var_cvar(
    const double* losses,
    const double* probs,
    size_t n,
    double alpha,
    gravity_risk_summary_t* out_summary,
    uint8_t* scratch_buf,
    size_t scratch_bytes) {
    if (n == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (losses == nullptr || out_summary == nullptr || scratch_buf == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    gravity::plan::ScratchArena arena{
        std::span<std::byte>(reinterpret_cast<std::byte*>(scratch_buf), scratch_bytes)};
    const auto probs_span =
        probs != nullptr ? std::span<const Real>(probs, n) : std::span<const Real>{};
    const auto res = gravity::plan::eval_var_cvar(
        std::span<const Real>(losses, n), probs_span, alpha, arena);
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    out_summary->alpha = res->alpha;
    out_summary->var = res->var;
    out_summary->cvar = res->cvar;
    out_summary->mean_loss = res->mean_loss;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_filter_pareto(
    const double* objectives_row_major,
    size_t num_candidates,
    size_t num_objectives,
    uint8_t* out_is_nondominated,
    uint32_t* out_frontier_count) {
    if (num_candidates == 0U || num_objectives == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (objectives_row_major == nullptr || out_is_nondominated == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    const auto res = gravity::plan::filter_pareto_nondominated(
        std::span<const Real>(objectives_row_major, num_candidates * num_objectives),
        num_candidates,
        num_objectives,
        std::span<std::uint8_t>(out_is_nondominated, num_candidates));
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    if (out_frontier_count != nullptr) {
        *out_frontier_count = *res;
    }
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_solve_keeney_raiffa_k(
    const double* k_weights,
    size_t n,
    double* out_k) {
    if (n == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (k_weights == nullptr || out_k == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    const auto res = gravity::plan::solve_keeney_raiffa_k(std::span<const Real>(k_weights, n));
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    *out_k = *res;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_eval_cusum_drift(
    const double* observations,
    size_t n,
    double target_mean,
    double k_slack,
    double h_threshold,
    gravity_drift_status_t* out_status) {
    if (out_status == nullptr || (n > 0U && observations == nullptr)) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    const auto res = gravity::plan::eval_cusum_drift(
        std::span<const Real>(observations, n), target_mean, k_slack, h_threshold);
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    out_status->upper_stat = res->upper_stat;
    out_status->lower_stat = res->lower_stat;
    out_status->alarm_index = res->alarm_index;
    out_status->alarm_triggered = res->alarm_triggered ? 1 : 0;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_solve_cvar_milp(
    size_t num_vars,
    const double* expected_utility_coeffs,
    const double* lower_bounds,
    const double* upper_bounds,
    const uint8_t* var_kinds,
    size_t num_scenarios,
    const double* scenario_losses_row_major,
    const double* scenario_offsets,
    const double* scenario_probs,
    double alpha,
    double risk_aversion,
    int32_t has_cvar_cap,
    double cvar_cap,
    size_t num_inequalities,
    const double* ineq_coeffs_row_major,
    const double* ineq_rhs,
    uint32_t max_bb_nodes,
    double* out_x,
    gravity_cvar_milp_result_t* out_result) {
    if (num_vars == 0U || num_scenarios == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (expected_utility_coeffs == nullptr || lower_bounds == nullptr ||
        upper_bounds == nullptr || var_kinds == nullptr ||
        scenario_losses_row_major == nullptr || out_x == nullptr ||
        out_result == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    if (num_inequalities > 0U && (ineq_coeffs_row_major == nullptr || ineq_rhs == nullptr)) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    for (size_t i = 0; i < num_vars; ++i) {
        if (var_kinds[i] > 2U) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
    }

    gravity::plan::CvarMilpProblemView view{};
    view.num_vars = num_vars;
    view.expected_utility_coeffs = std::span<const Real>(expected_utility_coeffs, num_vars);
    view.lower_bounds = std::span<const Real>(lower_bounds, num_vars);
    view.upper_bounds = std::span<const Real>(upper_bounds, num_vars);
    view.var_kinds = std::span<const gravity::plan::CvarVarKind>(
        reinterpret_cast<const gravity::plan::CvarVarKind*>(var_kinds), num_vars);
    view.num_scenarios = num_scenarios;
    view.scenario_losses_row_major =
        std::span<const Real>(scenario_losses_row_major, num_scenarios * num_vars);
    view.scenario_offsets = scenario_offsets != nullptr
                                ? std::span<const Real>(scenario_offsets, num_scenarios)
                                : std::span<const Real>{};
    view.scenario_probs = scenario_probs != nullptr
                              ? std::span<const Real>(scenario_probs, num_scenarios)
                              : std::span<const Real>{};
    view.alpha = alpha;
    view.risk_aversion = risk_aversion;
    view.has_cvar_cap = (has_cvar_cap != 0);
    view.cvar_cap = cvar_cap;
    view.num_inequalities = num_inequalities;
    view.ineq_coeffs_row_major =
        num_inequalities > 0U
            ? std::span<const Real>(ineq_coeffs_row_major, num_inequalities * num_vars)
            : std::span<const Real>{};
    view.ineq_rhs = num_inequalities > 0U
                        ? std::span<const Real>(ineq_rhs, num_inequalities)
                        : std::span<const Real>{};
    view.max_bb_nodes = max_bb_nodes;

    const auto res = gravity::plan::solve_cvar_milp(view, std::span<Real>(out_x, num_vars));
    if (!res) {
        return to_ffi_status(res.error().code);
    }

    out_result->expected_utility = res->expected_utility;
    out_result->var_alpha = res->var_alpha;
    out_result->cvar_alpha = res->cvar_alpha;
    out_result->risk_adjusted_objective = res->risk_adjusted_objective;
    out_result->nodes_explored = res->nodes_explored;
    out_result->is_optimal = res->is_optimal ? 1 : 0;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_eval_evpi_gate(
    const double* utilities_row_major,
    size_t num_alternatives,
    size_t num_scenarios,
    double proposed_info_cost,
    gravity_evpi_report_t* out_report) {
    if (num_alternatives == 0U || num_scenarios == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (utilities_row_major == nullptr || out_report == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    const auto res = gravity::plan::eval_evpi_gate(
        std::span<const Real>(utilities_row_major, num_alternatives * num_scenarios),
        num_alternatives,
        num_scenarios,
        proposed_info_cost);
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    out_report->evpi = res->evpi;
    out_report->expected_value_with_perfect_info = res->expected_value_with_perfect_info;
    out_report->expected_value_without_info = res->expected_value_without_info;
    out_report->best_prior_alternative = res->best_prior_alternative;
    out_report->proceed_to_evsi = res->proceed_to_evsi ? 1 : 0;
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_generate_sobol_normals(
    size_t num_samples,
    size_t num_dims,
    uint64_t seed,
    double* out_normals_row_major) {
    if (num_samples == 0U || num_dims == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (out_normals_row_major == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }
    const auto res = gravity::plan::generate_sobol_normals(
        num_samples,
        num_dims,
        seed,
        std::span<Real>(out_normals_row_major, num_samples * num_dims));
    if (!res) {
        return to_ffi_status(res.error().code);
    }
    return GRAVITY_PLAN_OK;
}

int32_t gravity_plan_rank_postures(
    const gravity_posture_candidate_t* candidates,
    size_t num_candidates,
    double weight_gain,
    double weight_downside,
    double weight_diversification,
    gravity_ranked_posture_t* out_ranked,
    uint32_t* out_recommended_index) {
    if (num_candidates == 0U) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    if (candidates == nullptr || out_ranked == nullptr || out_recommended_index == nullptr) {
        return GRAVITY_PLAN_ERR_NULL_POINTER;
    }

    constexpr size_t kMaxStackPostures = 16;
    if (num_candidates > kMaxStackPostures) {
        return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
    }
    gravity::plan::PostureCandidate cands[kMaxStackPostures]{};
    gravity::plan::RankedPosture ranked[kMaxStackPostures]{};
    for (size_t i = 0; i < num_candidates; ++i) {
        cands[i].candidate_id = candidates[i].candidate_id;
        cands[i].expected_gain = candidates[i].expected_gain;
        cands[i].stress_downside = candidates[i].stress_downside;
        cands[i].diversification_score = candidates[i].diversification_score;
        cands[i].feasible = (candidates[i].feasible != 0);
    }

    const auto res = gravity::plan::rank_postures(
        std::span<const gravity::plan::PostureCandidate>(cands, num_candidates),
        weight_gain,
        weight_downside,
        weight_diversification,
        std::span<gravity::plan::RankedPosture>(ranked, num_candidates));
    if (!res) {
        return to_ffi_status(res.error().code);
    }

    for (size_t i = 0; i < num_candidates; ++i) {
        out_ranked[i].candidate_id = ranked[i].candidate_id;
        out_ranked[i].composite_score = ranked[i].composite_score;
        out_ranked[i].rank = ranked[i].rank;
        out_ranked[i].feasible = ranked[i].feasible ? 1 : 0;
    }
    *out_recommended_index = *res;
    return GRAVITY_PLAN_OK;
}

}  // extern "C"
