/// @file planner_ffi.cpp
/// @brief `extern "C"` ABI implementation bridging `planner_ffi.h` into
/// `gravity::plan` with a `noexcept` exception firewall, audited span adoption,
/// and zero hot-path dynamic heap allocations.

#include "planner_ffi.h"

#include "gravity/cvar_milp.hpp"
#include "gravity/plan_core.hpp"
#include "gravity/resource.hpp"
#include "gravity/risk_mpc.hpp"
#include "gravity/scheduling.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <type_traits>
#include <utility>
#include <vector>

namespace {

using gravity::plan::EfficiencyNetValueRecord;
using gravity::plan::PlanErrorCode;
using gravity::plan::Real;
using gravity::plan::ffi_guard;
using gravity::plan::unsafe_adopt_c_buffer;
using gravity::plan::unsafe_adopt_c_bytes;
using gravity::plan::unsafe_adopt_mutable_c_bytes;

static_assert(std::is_standard_layout_v<gravity_feasibility_report_t> &&
              std::is_trivially_copyable_v<gravity_feasibility_report_t>);
static_assert(std::is_standard_layout_v<gravity_efficiency_record_t> &&
              std::is_trivially_copyable_v<gravity_efficiency_record_t>);
static_assert(std::is_standard_layout_v<gravity_schedule_edge_t> &&
              std::is_trivially_copyable_v<gravity_schedule_edge_t>);
static_assert(std::is_standard_layout_v<gravity_pert_estimate_t> &&
              std::is_trivially_copyable_v<gravity_pert_estimate_t>);
static_assert(std::is_standard_layout_v<gravity_qmc_pert_summary_t> &&
              std::is_trivially_copyable_v<gravity_qmc_pert_summary_t>);
static_assert(std::is_standard_layout_v<gravity_schedule_candidate_t> &&
              std::is_trivially_copyable_v<gravity_schedule_candidate_t>);
static_assert(std::is_standard_layout_v<gravity_ranked_schedule_t> &&
              std::is_trivially_copyable_v<gravity_ranked_schedule_t>);
static_assert(std::is_standard_layout_v<gravity_projection_result_t> &&
              std::is_trivially_copyable_v<gravity_projection_result_t>);
static_assert(std::is_standard_layout_v<gravity_sfa_record_t> &&
              std::is_trivially_copyable_v<gravity_sfa_record_t>);
static_assert(std::is_standard_layout_v<gravity_risk_summary_t> &&
              std::is_trivially_copyable_v<gravity_risk_summary_t>);
static_assert(std::is_standard_layout_v<gravity_drift_status_t> &&
              std::is_trivially_copyable_v<gravity_drift_status_t>);
static_assert(std::is_standard_layout_v<gravity_cvar_milp_result_t> &&
              std::is_trivially_copyable_v<gravity_cvar_milp_result_t>);
static_assert(std::is_standard_layout_v<gravity_evpi_report_t> &&
              std::is_trivially_copyable_v<gravity_evpi_report_t>);
static_assert(std::is_standard_layout_v<gravity_posture_candidate_t> &&
              std::is_trivially_copyable_v<gravity_posture_candidate_t>);
static_assert(std::is_standard_layout_v<gravity_ranked_posture_t> &&
              std::is_trivially_copyable_v<gravity_ranked_posture_t>);
static_assert(static_cast<std::int32_t>(PlanErrorCode::NullPointerArgument) ==
              GRAVITY_PLAN_ERR_NULL_POINTER);

[[nodiscard]] constexpr std::int32_t to_ffi_status(PlanErrorCode code) noexcept {
    return static_cast<std::int32_t>(code);
}

[[nodiscard]] constexpr bool mul_overflows(std::size_t a, std::size_t b) noexcept {
    return (b != 0uz) && (a > (std::numeric_limits<std::size_t>::max() / b));
}

/// @brief Converts caller-owned `gravity_schedule_edge_t` arrays into internal
/// `ScheduleEdge` spans inside `scratch` with zero heap allocation.
[[nodiscard]] gravity::plan::PlanResult<std::span<gravity::plan::ScheduleEdge>>
convert_ffi_edges(const gravity_schedule_edge_t* edges,
                  std::size_t num_edges,
                  gravity::plan::ScratchArena& scratch) noexcept {
    if (num_edges == 0uz) {
        return std::span<gravity::plan::ScheduleEdge>{};
    }
    if (edges == nullptr) {
        return std::unexpected(gravity::plan::PlanError{
            .code=PlanErrorCode::NullPointerArgument,
            .context="edges pointer is null while num_edges > 0",
            .diagnostic_value=static_cast<Real>(num_edges),
        });
    }
    auto buf_res = scratch.allocate<gravity::plan::ScheduleEdge>(num_edges);
    if (!buf_res) {
        return std::unexpected(buf_res.error());
    }
    const auto in_edges = unsafe_adopt_c_buffer(edges, num_edges);
    auto out = *buf_res;
    for (std::size_t i = 0uz; i < num_edges; ++i) {
        if (in_edges[i].type > 3U) {
            return std::unexpected(gravity::plan::PlanError{
                .code=PlanErrorCode::DimensionMismatch,
                .context="ScheduleEdge type must be 0..3",
                .diagnostic_value=static_cast<Real>(in_edges[i].type),
            });
        }
        out[i].from = in_edges[i].from;
        out[i].to = in_edges[i].to;
        out[i].lag = in_edges[i].lag;
        out[i].type = static_cast<gravity::plan::DepType>(in_edges[i].type);
    }
    return out;
}

}  // namespace

extern "C" {

GRAVITY_PLANNER_API uint32_t GRAVITY_PLANNER_CALL gravity_plan_abi_version() GRAVITY_PLANNER_NOEXCEPT {
    return GRAVITY_PLANNER_ABI_VERSION;
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_validate_box_constraints(
    const double* x,
    const double* lower,
    const double* upper,
    size_t n,
    double tol,
    gravity_feasibility_report_t* out_report) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (out_report == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        if (n > 0uz && (x == nullptr || lower == nullptr || upper == nullptr)) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        if (!std::isfinite(tol) || tol < 0.0) {
            return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
        }

        const auto res = gravity::plan::check_box_and_finite(
            unsafe_adopt_c_buffer(x, n),
            unsafe_adopt_c_buffer(lower, n),
            unsafe_adopt_c_buffer(upper, n),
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
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_validate_comparison_k(
    size_t num_alternatives) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        const auto res = gravity::plan::validate_comparison_cardinality(num_alternatives);
        if (!res.has_value()) {
            return to_ffi_status(res.error().code);
        }
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API uint64_t GRAVITY_PLANNER_CALL gravity_plan_fnv1a64(
    const uint8_t* data,
    size_t len) GRAVITY_PLANNER_NOEXCEPT {
    return gravity::plan::fnv1a_64(unsafe_adopt_c_bytes(data, len));
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_eval_efficiency_vs_net_value(
    const double* expected_yield,
    const double* total_cost,
    size_t k,
    double output_price,
    gravity_efficiency_record_t* out_records) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (k == 0uz) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (expected_yield == nullptr || total_cost == nullptr || out_records == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        if (!std::isfinite(output_price) || output_price < 0.0) {
            return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
        }

        const auto yield_span = unsafe_adopt_c_buffer(expected_yield, k);
        const auto cost_span = unsafe_adopt_c_buffer(total_cost, k);
        const auto out_span = unsafe_adopt_c_buffer(out_records, k);

        // Evaluate element-by-element directly into caller-owned out_records with
        // zero intermediate heap or fixed stack-size limits.
        for (std::size_t i = 0uz; i < k; ++i) {
            std::array<EfficiencyNetValueRecord, 1> rec{};
            const auto res = gravity::plan::eval_efficiency_and_net_value(
                yield_span.subspan(i, 1uz),
                cost_span.subspan(i, 1uz),
                output_price,
                rec);
            if (!res.has_value()) {
                return to_ffi_status(res.error().code);
            }
            out_span[i].total_cost = rec[0].total_cost;
            out_span[i].gross_value = rec[0].gross_value;
            out_span[i].efficiency_ratio = rec[0].efficiency_ratio;
            out_span[i].net_value = rec[0].net_value;
        }
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_solve_cpm(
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
    size_t scratch_bytes) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_activities == 0U) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (durations == nullptr || out_es == nullptr || out_ef == nullptr ||
            out_ls == nullptr || out_lf == nullptr || out_total_float == nullptr ||
            out_is_critical == nullptr || out_makespan == nullptr || scratch_buf == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }

        const auto v_count = static_cast<std::size_t>(num_activities);
        gravity::plan::ScratchArena arena{unsafe_adopt_mutable_c_bytes(scratch_buf, scratch_bytes)};
        auto conv = convert_ffi_edges(edges, num_edges, arena);
        if (!conv) {
            return to_ffi_status(conv.error().code);
        }

        auto net_res = gravity::plan::build_schedule_network(num_activities, *conv, arena);
        if (!net_res) {
            return to_ffi_status(net_res.error().code);
        }

        gravity::plan::CpmOutput cpm_out{};
        cpm_out.es = unsafe_adopt_c_buffer(out_es, v_count);
        cpm_out.ef = unsafe_adopt_c_buffer(out_ef, v_count);
        cpm_out.ls = unsafe_adopt_c_buffer(out_ls, v_count);
        cpm_out.lf = unsafe_adopt_c_buffer(out_lf, v_count);
        cpm_out.total_float = unsafe_adopt_c_buffer(out_total_float, v_count);
        cpm_out.is_critical = unsafe_adopt_c_buffer(out_is_critical, v_count);

        const std::span<std::uint32_t> cycle_span = unsafe_adopt_c_buffer(out_cycle_nodes, v_count);

        const auto res = gravity::plan::solve_cpm(
            *net_res,
            unsafe_adopt_c_buffer(durations, v_count),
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
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_simulate_qmc_pert(
    uint32_t num_activities,
    const gravity_schedule_edge_t* edges,
    size_t num_edges,
    const gravity_pert_estimate_t* estimates,
    uint32_t log2_samples,
    uint64_t seed,
    double* out_criticality_index,
    gravity_qmc_pert_summary_t* out_summary,
    uint8_t* scratch_buf,
    size_t scratch_bytes) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_activities == 0U) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (estimates == nullptr || out_criticality_index == nullptr || out_summary == nullptr ||
            scratch_buf == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }

        const auto v_count = static_cast<std::size_t>(num_activities);
        gravity::plan::ScratchArena arena{unsafe_adopt_mutable_c_bytes(scratch_buf, scratch_bytes)};
        auto conv = convert_ffi_edges(edges, num_edges, arena);
        if (!conv) {
            return to_ffi_status(conv.error().code);
        }
        auto net_res = gravity::plan::build_schedule_network(num_activities, *conv, arena);
        if (!net_res) {
            return to_ffi_status(net_res.error().code);
        }

        auto est_res = arena.allocate<gravity::plan::PertEstimate>(v_count);
        if (!est_res) {
            return to_ffi_status(est_res.error().code);
        }
        const auto in_est = unsafe_adopt_c_buffer(estimates, v_count);
        auto est_span = *est_res;
        for (std::size_t i = 0uz; i < v_count; ++i) {
            est_span[i].optimistic = in_est[i].optimistic;
            est_span[i].likely = in_est[i].likely;
            est_span[i].pessimistic = in_est[i].pessimistic;
        }

        const gravity::plan::QmcPertConfig cfg{
            .log2_samples = log2_samples,
            .seed = seed,
        };

        const auto sim_res = gravity::plan::simulate_qmc_pert(
            *net_res,
            est_span,
            cfg,
            unsafe_adopt_c_buffer(out_criticality_index, v_count),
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
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_solve_rcpsp(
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
    size_t scratch_bytes) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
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

        const auto v_count = static_cast<std::size_t>(num_activities);
        const auto r_count = static_cast<std::size_t>(num_resources);
        if (mul_overflows(v_count, r_count)) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }

        gravity::plan::ScratchArena arena{unsafe_adopt_mutable_c_bytes(scratch_buf, scratch_bytes)};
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
        prob.durations = unsafe_adopt_c_buffer(durations, v_count);
        prob.num_resources = num_resources;
        prob.capacities = unsafe_adopt_c_buffer(capacities, r_count);
        prob.demands = unsafe_adopt_c_buffer(demands, v_count * r_count);
        prob.max_horizon = max_horizon;

        const auto solve_res = gravity::plan::solve_rcpsp(
            prob,
            static_cast<gravity::plan::RcpspScheme>(scheme),
            unsafe_adopt_c_buffer(out_start_times, v_count),
            unsafe_adopt_c_buffer(out_finish_times, v_count),
            arena);
        if (!solve_res) {
            return to_ffi_status(solve_res.error().code);
        }
        *out_makespan = solve_res->makespan;
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_rank_schedules(
    const gravity_schedule_candidate_t* candidates,
    size_t num_candidates,
    double weight_p80,
    double weight_p95,
    double weight_cost,
    gravity_ranked_schedule_t* out_ranked) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_candidates < 2uz) {
            return GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES;
        }
        if (num_candidates > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max())) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (candidates == nullptr || out_ranked == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        if (!std::isfinite(weight_p80) || !std::isfinite(weight_p95) || !std::isfinite(weight_cost) ||
            weight_p80 < 0.0 || weight_p95 < 0.0 || weight_cost < 0.0) {
            return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
        }

        const auto cand_span = unsafe_adopt_c_buffer(candidates, num_candidates);
        const auto ranked_span = unsafe_adopt_c_buffer(out_ranked, num_candidates);

        // Score directly into caller-owned out_ranked with zero heap allocations.
        for (std::size_t i = 0uz; i < num_candidates; ++i) {
            const auto& c = cand_span[i];
            if (!std::isfinite(c.p50) || !std::isfinite(c.p80) || !std::isfinite(c.p95) ||
                !std::isfinite(c.mean_makespan) || !std::isfinite(c.total_cost)) {
                return GRAVITY_PLAN_ERR_NON_FINITE_INPUT;
            }
            ranked_span[i].candidate_id = c.candidate_id;
            ranked_span[i].composite_score =
                weight_p80 * c.p80 + weight_p95 * c.p95 + weight_cost * c.total_cost;
            ranked_span[i].feasible = (c.feasible != 0) ? 1 : 0;
            ranked_span[i].rank = 0U;
        }

        std::ranges::sort(ranked_span,
                          [](const gravity_ranked_schedule_t& a, const gravity_ranked_schedule_t& b) noexcept {
                              if (a.feasible != b.feasible) {
                                  return a.feasible > b.feasible;
                              }
                              if (a.composite_score != b.composite_score) {
                                  return a.composite_score < b.composite_score;
                              }
                              return a.candidate_id < b.candidate_id;
                          });

        for (std::size_t i = 0uz; i < num_candidates; ++i) {
            ranked_span[i].rank = static_cast<std::uint32_t>(i + 1uz);
        }
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_project_box_budget(
    const double* x_raw,
    const double* lower,
    const double* upper,
    const double* cost,
    size_t n,
    double budget,
    uint8_t mode,
    double* out_x,
    gravity_projection_result_t* out_result) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (n == 0uz || mode > 1U) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (x_raw == nullptr || lower == nullptr || upper == nullptr || cost == nullptr ||
            out_x == nullptr || out_result == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }

        const auto x_s = unsafe_adopt_c_buffer(x_raw, n);
        const auto lo_s = unsafe_adopt_c_buffer(lower, n);
        const auto hi_s = unsafe_adopt_c_buffer(upper, n);
        const auto c_s = unsafe_adopt_c_buffer(cost, n);
        const auto out_s = unsafe_adopt_c_buffer(out_x, n);

        const auto res = (mode == 0U)
                             ? gravity::plan::project_baseline_excess_scaling(x_s, lo_s, hi_s, c_s,
                                                                              budget, out_s)
                             : gravity::plan::project_euclidean_box_budget(x_s, lo_s, hi_s, c_s,
                                                                           budget, out_s);
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        out_result->total_spend = res->total_spend;
        out_result->multiplier = res->multiplier;
        out_result->budget_bound = res->budget_bound ? 1 : 0;
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_eval_sfa(
    double sigma_v,
    double sigma_u,
    double mu,
    const double* eps,
    size_t n,
    gravity_sfa_record_t* out_records) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (n == 0uz) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (eps == nullptr || out_records == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        const auto eps_span = unsafe_adopt_c_buffer(eps, n);
        const auto out_span = unsafe_adopt_c_buffer(out_records, n);
        const gravity::plan::SfaParams params{.sigma_v = sigma_v, .sigma_u = sigma_u, .mu = mu};
        for (std::size_t i = 0uz; i < n; ++i) {
            const auto res = gravity::plan::eval_sfa_efficiency(params, eps_span[i]);
            if (!res) {
                return to_ffi_status(res.error().code);
            }
            out_span[i].jlms = res->jlms;
            out_span[i].plugin_te = res->plugin_te;
            out_span[i].battese_coelli = res->battese_coelli;
        }
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_fit_gamma_glm(
    const double* x_row_major,
    size_t n_rows,
    size_t n_cols,
    const double* y,
    double* out_beta,
    uint32_t* out_iterations,
    int32_t* out_converged,
    uint8_t* scratch_buf,
    size_t scratch_bytes) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (n_rows == 0uz || n_cols == 0uz || n_rows < n_cols || mul_overflows(n_rows, n_cols)) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (x_row_major == nullptr || y == nullptr || out_beta == nullptr || scratch_buf == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        gravity::plan::ScratchArena arena{unsafe_adopt_mutable_c_bytes(scratch_buf, scratch_bytes)};
        const auto res = gravity::plan::fit_gamma_glm_irls_qr(
            unsafe_adopt_c_buffer(x_row_major, n_rows * n_cols),
            n_rows,
            n_cols,
            unsafe_adopt_c_buffer(y, n_rows),
            unsafe_adopt_c_buffer(out_beta, n_cols),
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
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_eval_var_cvar(
    const double* losses,
    const double* probs,
    size_t n,
    double alpha,
    gravity_risk_summary_t* out_summary,
    uint8_t* scratch_buf,
    size_t scratch_bytes) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (n == 0uz) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (losses == nullptr || out_summary == nullptr || scratch_buf == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        gravity::plan::ScratchArena arena{unsafe_adopt_mutable_c_bytes(scratch_buf, scratch_bytes)};
        const auto probs_span = unsafe_adopt_c_buffer(probs, n);
        const auto res = gravity::plan::eval_var_cvar(
            unsafe_adopt_c_buffer(losses, n), probs_span, alpha, arena);
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        out_summary->alpha = res->alpha;
        out_summary->var = res->var;
        out_summary->cvar = res->cvar;
        out_summary->mean_loss = res->mean_loss;
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_filter_pareto(
    const double* objectives_row_major,
    size_t num_candidates,
    size_t num_objectives,
    uint8_t* out_is_nondominated,
    uint32_t* out_frontier_count) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_candidates == 0uz || num_objectives == 0uz ||
            mul_overflows(num_candidates, num_objectives)) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (objectives_row_major == nullptr || out_is_nondominated == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        const auto res = gravity::plan::filter_pareto_nondominated(
            unsafe_adopt_c_buffer(objectives_row_major, num_candidates * num_objectives),
            num_candidates,
            num_objectives,
            unsafe_adopt_c_buffer(out_is_nondominated, num_candidates));
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        if (out_frontier_count != nullptr) {
            *out_frontier_count = *res;
        }
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_solve_keeney_raiffa_k(
    const double* k_weights,
    size_t n,
    double* out_k) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (n == 0uz) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (k_weights == nullptr || out_k == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        const auto res = gravity::plan::solve_keeney_raiffa_k(unsafe_adopt_c_buffer(k_weights, n));
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        *out_k = *res;
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_eval_cusum_drift(
    const double* observations,
    size_t n,
    double target_mean,
    double k_slack,
    double h_threshold,
    gravity_drift_status_t* out_status) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (out_status == nullptr || (n > 0uz && observations == nullptr)) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        const auto res = gravity::plan::eval_cusum_drift(
            unsafe_adopt_c_buffer(observations, n), target_mean, k_slack, h_threshold);
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        out_status->upper_stat = res->upper_stat;
        out_status->lower_stat = res->lower_stat;
        out_status->alarm_index = res->alarm_index;
        out_status->alarm_triggered = res->alarm_triggered ? 1 : 0;
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_solve_cvar_milp(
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
    gravity_cvar_milp_result_t* out_result) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_vars == 0uz || num_scenarios == 0uz ||
            mul_overflows(num_scenarios, num_vars) ||
            mul_overflows(num_inequalities, num_vars)) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (expected_utility_coeffs == nullptr || lower_bounds == nullptr ||
            upper_bounds == nullptr || var_kinds == nullptr ||
            scenario_losses_row_major == nullptr || out_x == nullptr ||
            out_result == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        if (num_inequalities > 0uz && (ineq_coeffs_row_major == nullptr || ineq_rhs == nullptr)) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }

        // Validate and convert uint8_t var_kinds into typed CvarVarKind values without
        // strict-aliasing UB or reinterpret_cast (SBO inline array for <= 64 variables).
        const auto raw_kinds = unsafe_adopt_c_buffer(var_kinds, num_vars);
        std::array<gravity::plan::CvarVarKind, 64> stack_kinds{};
        std::vector<gravity::plan::CvarVarKind> heap_kinds;
        const std::span<gravity::plan::CvarVarKind> kinds_span =
            (num_vars <= stack_kinds.size())
                ? std::span<gravity::plan::CvarVarKind>{stack_kinds}.first(num_vars)
                : [&]() -> std::span<gravity::plan::CvarVarKind> {
                      heap_kinds.resize(num_vars);
                      return std::span<gravity::plan::CvarVarKind>{heap_kinds};
                  }();

        for (std::size_t i = 0uz; i < num_vars; ++i) {
            if (raw_kinds[i] > 2U) {
                return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
            }
            kinds_span[i] = static_cast<gravity::plan::CvarVarKind>(raw_kinds[i]);
        }

        gravity::plan::CvarMilpProblemView view{};
        view.num_vars = num_vars;
        view.expected_utility_coeffs = unsafe_adopt_c_buffer(expected_utility_coeffs, num_vars);
        view.lower_bounds = unsafe_adopt_c_buffer(lower_bounds, num_vars);
        view.upper_bounds = unsafe_adopt_c_buffer(upper_bounds, num_vars);
        view.var_kinds = kinds_span;
        view.num_scenarios = num_scenarios;
        view.scenario_losses_row_major =
            unsafe_adopt_c_buffer(scenario_losses_row_major, num_scenarios * num_vars);
        view.scenario_offsets = unsafe_adopt_c_buffer(scenario_offsets, num_scenarios);
        view.scenario_probs = unsafe_adopt_c_buffer(scenario_probs, num_scenarios);
        view.alpha = alpha;
        view.risk_aversion = risk_aversion;
        view.has_cvar_cap = (has_cvar_cap != 0);
        view.cvar_cap = cvar_cap;
        view.num_inequalities = num_inequalities;
        view.ineq_coeffs_row_major =
            unsafe_adopt_c_buffer(ineq_coeffs_row_major, num_inequalities * num_vars);
        view.ineq_rhs = unsafe_adopt_c_buffer(ineq_rhs, num_inequalities);
        view.max_bb_nodes = max_bb_nodes;

        const auto res = gravity::plan::solve_cvar_milp(view, unsafe_adopt_c_buffer(out_x, num_vars));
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
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_eval_evpi_gate(
    const double* utilities_row_major,
    size_t num_alternatives,
    size_t num_scenarios,
    double proposed_info_cost,
    gravity_evpi_report_t* out_report) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_alternatives == 0uz || num_scenarios == 0uz ||
            mul_overflows(num_alternatives, num_scenarios)) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (utilities_row_major == nullptr || out_report == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        const auto res = gravity::plan::eval_evpi_gate(
            unsafe_adopt_c_buffer(utilities_row_major, num_alternatives * num_scenarios),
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
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_generate_sobol_normals(
    size_t num_samples,
    size_t num_dims,
    uint64_t seed,
    double* out_normals_row_major) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_samples == 0uz || num_dims == 0uz || mul_overflows(num_samples, num_dims)) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (out_normals_row_major == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }
        const auto res = gravity::plan::generate_sobol_normals(
            num_samples,
            num_dims,
            seed,
            unsafe_adopt_c_buffer(out_normals_row_major, num_samples * num_dims));
        if (!res) {
            return to_ffi_status(res.error().code);
        }
        return GRAVITY_PLAN_OK;
    });
}

GRAVITY_PLANNER_API int32_t GRAVITY_PLANNER_CALL gravity_plan_rank_postures(
    const gravity_posture_candidate_t* candidates,
    size_t num_candidates,
    double weight_gain,
    double weight_downside,
    double weight_diversification,
    gravity_ranked_posture_t* out_ranked,
    uint32_t* out_recommended_index) GRAVITY_PLANNER_NOEXCEPT {
    return ffi_guard([=]() -> std::int32_t {
        if (num_candidates == 0uz) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        if (candidates == nullptr || out_ranked == nullptr || out_recommended_index == nullptr) {
            return GRAVITY_PLAN_ERR_NULL_POINTER;
        }

        constexpr std::size_t max_stack_postures = 16uz;
        if (num_candidates > max_stack_postures) {
            return GRAVITY_PLAN_ERR_DIMENSION_MISMATCH;
        }
        const auto in_cands = unsafe_adopt_c_buffer(candidates, num_candidates);
        const auto out_span = unsafe_adopt_c_buffer(out_ranked, num_candidates);

        std::array<gravity::plan::PostureCandidate, max_stack_postures> cands{};
        std::array<gravity::plan::RankedPosture, max_stack_postures> ranked{};
        const auto cands_slice = std::span<gravity::plan::PostureCandidate>{cands}.first(num_candidates);
        const auto ranked_slice = std::span<gravity::plan::RankedPosture>{ranked}.first(num_candidates);

        for (std::size_t i = 0uz; i < num_candidates; ++i) {
            cands_slice[i].candidate_id = in_cands[i].candidate_id;
            cands_slice[i].expected_gain = in_cands[i].expected_gain;
            cands_slice[i].stress_downside = in_cands[i].stress_downside;
            cands_slice[i].diversification_score = in_cands[i].diversification_score;
            cands_slice[i].feasible = (in_cands[i].feasible != 0);
        }

        const auto res = gravity::plan::rank_postures(
            cands_slice,
            weight_gain,
            weight_downside,
            weight_diversification,
            ranked_slice);
        if (!res) {
            return to_ffi_status(res.error().code);
        }

        for (std::size_t i = 0uz; i < num_candidates; ++i) {
            out_span[i].candidate_id = ranked_slice[i].candidate_id;
            out_span[i].composite_score = ranked_slice[i].composite_score;
            out_span[i].rank = ranked_slice[i].rank;
            out_span[i].feasible = ranked_slice[i].feasible ? 1 : 0;
        }
        *out_recommended_index = *res;
        return GRAVITY_PLAN_OK;
    });
}

}  // extern "C"
