/// @file planner_ffi.h
/// @brief Stable, host-agnostic `extern "C"` ABI hourglass for Gravity Server's
/// ISO C++23 Universal Mathematical Planning Engine.
///
/// Ownership & Thread-Safety Contract:
///   - All input and output arrays are caller-owned (.NET `[LibraryImport]` or C++ host).
///   - Zero C++ exceptions, `std::string`, or STL containers ever cross this ABI.
///   - Every exported function is stateless, re-entrant, and safe for concurrent
///     calls from multiple managed / OS threads on disjoint buffers.
///   - Hot-path functions perform zero dynamic heap allocations (`operator new`).
#ifndef GRAVITY_PLANNER_FFI_H
#define GRAVITY_PLANNER_FFI_H

#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32) || defined(__CYGWIN__)
#  if defined(GRAVITY_PLANNER_SHARED)
#    if defined(GRAVITY_PLANNER_EXPORTS)
#      define GRAVITY_PLANNER_API __declspec(dllexport)
#    else
#      define GRAVITY_PLANNER_API __declspec(dllimport)
#    endif
#  else
#    define GRAVITY_PLANNER_API
#  endif
#elif defined(__GNUC__) || defined(__clang__)
#  if defined(GRAVITY_PLANNER_SHARED)
#    define GRAVITY_PLANNER_API __attribute__((visibility("default")))
#  else
#    define GRAVITY_PLANNER_API
#  endif
#else
#  define GRAVITY_PLANNER_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

/// @brief Stable ABI version returned by `gravity_plan_abi_version()`.
#define GRAVITY_PLANNER_ABI_VERSION 1U

/// @brief Deterministic error codes matching `gravity::plan::PlanErrorCode`.
typedef enum gravity_plan_status_t {
    GRAVITY_PLAN_OK = 0,
    GRAVITY_PLAN_ERR_DIMENSION_MISMATCH = 1,
    GRAVITY_PLAN_ERR_ARENA_EXHAUSTED = 2,
    GRAVITY_PLAN_ERR_NON_FINITE_INPUT = 3,
    GRAVITY_PLAN_ERR_SINGULAR_MATRIX = 4,
    GRAVITY_PLAN_ERR_HARD_CONSTRAINT_VIOLATION = 5,
    GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES = 6,
    GRAVITY_PLAN_ERR_INFEASIBLE_BUDGET = 7,
    GRAVITY_PLAN_ERR_DUAL_BRACKET_FAILURE = 8,
    GRAVITY_PLAN_ERR_NON_CONCAVE_DUALITY_GAP = 9,
    GRAVITY_PLAN_ERR_LINE_SEARCH_FAILED = 10,
    GRAVITY_PLAN_ERR_MAX_ITERATIONS_REACHED = 11,
    GRAVITY_PLAN_ERR_CYCLIC_DEPENDENCY_GRAPH = 12,
    GRAVITY_PLAN_ERR_UNVERIFIED_DIAGNOSTICS = 13,
    GRAVITY_PLAN_ERR_NULL_POINTER = 14
} gravity_plan_status_t;

/// @brief POD feasibility report returned by `gravity_plan_validate_box_constraints`.
typedef struct gravity_feasibility_report_t {
    int32_t is_feasible;          ///< 1 if feasible, 0 otherwise.
    int32_t non_finite_detected;  ///< 1 if any NaN/Inf was encountered, 0 otherwise.
    double max_violation;         ///< Maximum constraint violation magnitude (0 when feasible).
    int32_t failing_index;        ///< 0-based index of first violation, or -1 when feasible.
} gravity_feasibility_report_t;

/// @brief POD side-by-side efficiency ratio (`eta`) and Net Value record (spec §5.2).
typedef struct gravity_efficiency_record_t {
    double total_cost;
    double gross_value;
    double efficiency_ratio;
    double net_value;
} gravity_efficiency_record_t;

/// @brief POD precedence edge for CSR ScheduleNetwork construction via FFI.
typedef struct gravity_schedule_edge_t {
    uint32_t from;  ///< 0-based predecessor activity index.
    uint32_t to;    ///< 0-based successor activity index.
    double lag;     ///< Signed lag (positive = delay, negative = lead).
    uint8_t type;   ///< 0=FS, 1=SS, 2=FF, 3=SF.
} gravity_schedule_edge_t;

/// @brief POD three-point Beta-PERT duration estimate (`optimistic <= likely <= pessimistic`).
typedef struct gravity_pert_estimate_t {
    double optimistic;
    double likely;
    double pessimistic;
} gravity_pert_estimate_t;

/// @brief POD QMC-PERT merge-bias simulation summary (§8.2).
typedef struct gravity_qmc_pert_summary_t {
    double pert_deterministic_makespan;
    double mean_makespan;
    double var_makespan;
    double merge_bias;
    double p50;
    double p80;
    double p95;
    uint32_t num_samples;
} gravity_qmc_pert_summary_t;

/// @brief POD candidate schedule metrics for `K >= 2` comparative ranking (§2.3).
typedef struct gravity_schedule_candidate_t {
    uint64_t candidate_id;
    double p50;
    double p80;
    double p95;
    double mean_makespan;
    double total_cost;
    int32_t feasible;  ///< 1 if hard-constraint feasible, 0 otherwise.
} gravity_schedule_candidate_t;

/// @brief POD ranked schedule candidate output.
typedef struct gravity_ranked_schedule_t {
    uint64_t candidate_id;
    double composite_score;
    uint32_t rank;     ///< 1-based rank (1 = best feasible candidate).
    int32_t feasible;  ///< 1 if feasible, 0 otherwise.
} gravity_ranked_schedule_t;

/// @brief POD diagnostics returned by `gravity_plan_project_box_budget` (§6.1).
typedef struct gravity_projection_result_t {
    double total_spend;
    double multiplier;    ///< `theta in [0,1]` (mode=0) or dual `tau* >= 0` (mode=1).
    int32_t budget_bound; ///< 1 if `c · x' == B`, 0 if budget was slack.
} gravity_projection_result_t;

/// @brief POD Stochastic Frontier Analysis efficiency record (§6.2).
typedef struct gravity_sfa_record_t {
    double jlms;
    double plugin_te;
    double battese_coelli;
} gravity_sfa_record_t;

/// @brief POD coherent tail-risk summary (VaR / Rockafellar-Uryasev CVaR, §7.2).
typedef struct gravity_risk_summary_t {
    double alpha;
    double var;
    double cvar;
    double mean_loss;
} gravity_risk_summary_t;

/// @brief POD sequential drift detector diagnostics (CUSUM / Page-Hinkley, §9.3).
typedef struct gravity_drift_status_t {
    double upper_stat;
    double lower_stat;
    int32_t alarm_index;
    int32_t alarm_triggered;
} gravity_drift_status_t;

/// @brief POD Rockafellar-Uryasev CVaR MILP solution summary.
typedef struct gravity_cvar_milp_result_t {
    double expected_utility;
    double var_alpha;
    double cvar_alpha;
    double risk_adjusted_objective;
    uint32_t nodes_explored;
    int32_t is_optimal;  ///< 1 if B&B tree exhausted to proven optimality, 0 if node cap reached.
} gravity_cvar_milp_result_t;

/// @brief POD fast EVPI upper-bound gate diagnostics.
typedef struct gravity_evpi_report_t {
    double evpi;
    double expected_value_with_perfect_info;
    double expected_value_without_info;
    uint32_t best_prior_alternative;
    int32_t proceed_to_evsi;  ///< 1 if proposed_info_cost < evpi, 0 if fast-rejected.
} gravity_evpi_report_t;

/// @brief POD candidate posture metrics for comparative ranking.
typedef struct gravity_posture_candidate_t {
    uint64_t candidate_id;
    double expected_gain;
    double stress_downside;
    double diversification_score;
    int32_t feasible;  ///< 1 if hard-constraint feasible, 0 otherwise.
} gravity_posture_candidate_t;

/// @brief POD ranked posture output.
typedef struct gravity_ranked_posture_t {
    uint64_t candidate_id;
    double composite_score;
    uint32_t rank;     ///< 1-based rank among feasible postures (0 if infeasible).
    int32_t feasible;  ///< 1 if feasible, 0 otherwise.
} gravity_ranked_posture_t;

/// @brief Returns `GRAVITY_PLANNER_ABI_VERSION` so managed/native hosts can verify binary compatibility at startup.
GRAVITY_PLANNER_API uint32_t gravity_plan_abi_version(void);

/// @brief Audits `x[0..n-1]` against hard box bounds `[lower[i], upper[i]]` and IEEE 754 finiteness.
///
/// @param x Candidate decision vector (length `n`, must be non-null if `n > 0`).
/// @param lower Lower bound vector (length `n`).
/// @param upper Upper bound vector (length `n`).
/// @param n Number of decision coordinates.
/// @param tol Feasibility tolerance (must be finite and >= 0).
/// @param out_report Caller-owned output report (must be non-null).
/// @return `GRAVITY_PLAN_OK` on completion, or a non-zero `gravity_plan_status_t` on invalid arguments.
GRAVITY_PLANNER_API int32_t gravity_plan_validate_box_constraints(
    const double* x,
    const double* lower,
    const double* upper,
    size_t n,
    double tol,
    gravity_feasibility_report_t* out_report);

/// @brief Enforces the comparative ranking cardinality gate (`k >= 2`).
///
/// @param num_alternatives Candidate set cardinality `K`.
/// @return `GRAVITY_PLAN_OK` if `K >= 2`, or `GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES` if `K < 2`.
GRAVITY_PLANNER_API int32_t gravity_plan_validate_comparison_k(size_t num_alternatives);

/// @brief Computes a deterministic 64-bit FNV-1a hash over `data[0..len-1]`.
/// Safe to pass `data == NULL` when `len == 0`.
GRAVITY_PLANNER_API uint64_t gravity_plan_fnv1a64(const uint8_t* data, size_t len);

/// @brief Evaluates efficiency ratio (`eta_k`) and Net Value (`p_y * Y_k - c_k`)
/// for `k` candidate alternatives into caller-owned `out_records[0..k-1]`.
///
/// @param expected_yield Array of expected outputs `Y_k` (length `k`).
/// @param total_cost Array of total costs `c_k` (length `k`).
/// @param k Number of candidate alternatives (`k >= 1`).
/// @param output_price Unit output price `p_y >= 0`.
/// @param out_records Caller-owned output buffer (length `k`).
/// @return `GRAVITY_PLAN_OK` on success, or an error code on invalid/non-finite inputs.
GRAVITY_PLANNER_API int32_t gravity_plan_eval_efficiency_vs_net_value(
    const double* expected_yield,
    const double* total_cost,
    size_t k,
    double output_price,
    gravity_efficiency_record_t* out_records);

/// @brief Runs deterministic CPM forward/backward passes on a flat precedence
/// graph using caller-owned scratch memory (zero heap allocations).
///
/// @param num_activities Number of activities `V >= 1`.
/// @param edges          Flat edge list (may be NULL when `num_edges == 0`).
/// @param num_edges      Number of precedence edges `E`.
/// @param durations      Non-negative activity durations (length `V`).
/// @param out_es         Caller-owned earliest start array (length `V`).
/// @param out_ef         Caller-owned earliest finish array (length `V`).
/// @param out_ls         Caller-owned latest start array (length `V`).
/// @param out_lf         Caller-owned latest finish array (length `V`).
/// @param out_total_float Caller-owned total float array (length `V`).
/// @param out_is_critical Caller-owned critical flags (0/1, length `V`).
/// @param out_makespan   Caller-owned scalar receiving project makespan.
/// @param out_cycle_nodes Optional caller-owned array (length `V`) populated with
///                       cycle-blocked activity indices when `GRAVITY_PLAN_ERR_CYCLIC_DEPENDENCY_GRAPH` is returned.
/// @param out_cycle_count Optional scalar receiving number of cycle-blocked nodes.
/// @param scratch_buf    Caller-owned 64-byte-aligned scratch buffer.
/// @param scratch_bytes  Size of `scratch_buf` in bytes.
/// @return `GRAVITY_PLAN_OK` on success, `GRAVITY_PLAN_ERR_CYCLIC_DEPENDENCY_GRAPH`
///         if cyclic, or another `gravity_plan_status_t` error code.
GRAVITY_PLANNER_API int32_t gravity_plan_solve_cpm(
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
    size_t scratch_bytes);

/// @brief Runs Owen-scrambled Sobol QMC-PERT simulation (§8.2) using caller-owned
/// scratch memory (zero heap allocations).
GRAVITY_PLANNER_API int32_t gravity_plan_simulate_qmc_pert(
    uint32_t num_activities,
    const gravity_schedule_edge_t* edges,
    size_t num_edges,
    const gravity_pert_estimate_t* estimates,
    uint32_t log2_samples,
    uint64_t seed,
    double* out_criticality_index,
    gravity_qmc_pert_summary_t* out_summary,
    uint8_t* scratch_buf,
    size_t scratch_bytes);

/// @brief Solves an RCPSP instance via Serial SGS (`scheme=0`) or Parallel SGS
/// (`scheme=1`) and verifies period-by-period capacity feasibility (§8.3).
GRAVITY_PLANNER_API int32_t gravity_plan_solve_rcpsp(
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
    size_t scratch_bytes);

/// @brief Ranks `K >= 2` schedule candidates while enforcing the hard-constraint
/// firewall and rejecting `K < 2` with `GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES`.
GRAVITY_PLANNER_API int32_t gravity_plan_rank_schedules(
    const gravity_schedule_candidate_t* candidates,
    size_t num_candidates,
    double weight_p80,
    double weight_p95,
    double weight_cost,
    gravity_ranked_schedule_t* out_ranked);

/// @brief Projects `x_raw` onto `{x : lower <= x <= upper, cost · x <= budget}`
/// using Baseline-Preserving Excess Scaling (`mode=0`) or Nearest-Point
/// Euclidean Water-Filling (`mode=1`). Rejects `cost · lower > budget` with
/// `GRAVITY_PLAN_ERR_INFEASIBLE_BUDGET`.
GRAVITY_PLANNER_API int32_t gravity_plan_project_box_budget(
    const double* x_raw,
    const double* lower,
    const double* upper,
    const double* cost,
    size_t n,
    double budget,
    uint8_t mode,
    double* out_x,
    gravity_projection_result_t* out_result);

/// @brief Evaluates stable binary64 JLMS and Battese-Coelli SFA efficiency
/// predictors across `n` composed residuals `eps[0..n-1]` using sign-split
/// `erfcx` and the 5-term asymptotic series at `z <= -40`.
GRAVITY_PLANNER_API int32_t gravity_plan_eval_sfa(
    double sigma_v,
    double sigma_u,
    double mu,
    const double* eps,
    size_t n,
    gravity_sfa_record_t* out_records);

/// @brief Fits a log-link Gamma GLM via Householder-QR IRLS into `out_beta[0..n_cols-1]`.
/// Rejects rank-deficient design matrices with `GRAVITY_PLAN_ERR_SINGULAR_MATRIX`.
GRAVITY_PLANNER_API int32_t gravity_plan_fit_gamma_glm(
    const double* x_row_major,
    size_t n_rows,
    size_t n_cols,
    const double* y,
    double* out_beta,
    uint32_t* out_iterations,
    int32_t* out_converged,
    uint8_t* scratch_buf,
    size_t scratch_bytes);

/// @brief Computes exact finite-scenario VaR and coherent Rockafellar-Uryasev
/// CVaR at confidence level `alpha in (0, 1)` (`probs` may be NULL for uniform).
GRAVITY_PLANNER_API int32_t gravity_plan_eval_var_cvar(
    const double* losses,
    const double* probs,
    size_t n,
    double alpha,
    gravity_risk_summary_t* out_summary,
    uint8_t* scratch_buf,
    size_t scratch_bytes);

/// @brief Filters `num_candidates` minimization objective rows for strict
/// Pareto non-dominance (`out_is_nondominated[i] = 1` iff on frontier).
GRAVITY_PLANNER_API int32_t gravity_plan_filter_pareto(
    const double* objectives_row_major,
    size_t num_candidates,
    size_t num_objectives,
    uint8_t* out_is_nondominated,
    uint32_t* out_frontier_count);

/// @brief Solves the Keeney-Raiffa multiplicative scaling constant `K > -1`.
GRAVITY_PLANNER_API int32_t gravity_plan_solve_keeney_raiffa_k(
    const double* k_weights,
    size_t n,
    double* out_k);

/// @brief Runs two-sided sequential CUSUM drift detection over `observations`.
GRAVITY_PLANNER_API int32_t gravity_plan_eval_cusum_drift(
    const double* observations,
    size_t n,
    double target_mean,
    double k_slack,
    double h_threshold,
    gravity_drift_status_t* out_status);

/// @brief Solves a mixed-integer Rockafellar-Uryasev CVaR_alpha optimization problem
/// with linear inequalities and optional hard CVaR cap, performing an independent
/// post-solve hard-feasibility audit before returning.
///
/// @param num_vars                 Number of decision variables `n >= 1`.
/// @param expected_utility_coeffs  Length `n` objective coefficients `c` (maximized).
/// @param lower_bounds             Length `n` lower bounds `l`.
/// @param upper_bounds             Length `n` upper bounds `u`.
/// @param var_kinds                Length `n` kinds (`0=Continuous, 1=Integer, 2=Binary`).
/// @param num_scenarios            Number of scenarios `S >= 1`.
/// @param scenario_losses_row_major Row-major `S x n` scenario loss matrix.
/// @param scenario_offsets         Optional length `S` constant offsets (NULL = all 0).
/// @param scenario_probs           Optional length `S` probabilities summing to 1 (NULL = uniform).
/// @param alpha                    Confidence level in `(0, 1)`.
/// @param risk_aversion            Non-negative CVaR penalty weight `lambda >= 0`.
/// @param has_cvar_cap             1 to enforce `CVaR_alpha(x) <= cvar_cap`, 0 otherwise.
/// @param cvar_cap                 Hard CVaR upper bound (used when `has_cvar_cap == 1`).
/// @param num_inequalities         Number of linear inequalities `A x <= b`.
/// @param ineq_coeffs_row_major    Row-major `num_inequalities x n` matrix (may be NULL if 0).
/// @param ineq_rhs                 Length `num_inequalities` RHS vector (may be NULL if 0).
/// @param max_bb_nodes             Max Branch-and-Bound nodes (0 = default 4096).
/// @param out_x                    Caller-owned optimal decision vector (length `n`).
/// @param out_result               Caller-owned audited summary struct (non-NULL).
GRAVITY_PLANNER_API int32_t gravity_plan_solve_cvar_milp(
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
    gravity_cvar_milp_result_t* out_result);

/// @brief Evaluates empirical EVPI from row-major `num_alternatives x num_scenarios`
/// synchronized utility draws and gates `proposed_info_cost`.
GRAVITY_PLANNER_API int32_t gravity_plan_eval_evpi_gate(
    const double* utilities_row_major,
    size_t num_alternatives,
    size_t num_scenarios,
    double proposed_info_cost,
    gravity_evpi_report_t* out_report);

/// @brief Generates a row-major `num_samples x num_dims` matrix of Owen-scrambled
/// Joe-Kuo Sobol standard-normal draws into caller-owned `out_normals_row_major`.
GRAVITY_PLANNER_API int32_t gravity_plan_generate_sobol_normals(
    size_t num_samples,
    size_t num_dims,
    uint64_t seed,
    double* out_normals_row_major);

/// @brief Comparatively ranks candidate postures enforcing the hard-constraint
/// firewall and returning the 0-based recommended index in `out_recommended_index`.
GRAVITY_PLANNER_API int32_t gravity_plan_rank_postures(
    const gravity_posture_candidate_t* candidates,
    size_t num_candidates,
    double weight_gain,
    double weight_downside,
    double weight_diversification,
    gravity_ranked_posture_t* out_ranked,
    uint32_t* out_recommended_index);

#ifdef __cplusplus
}
#endif

#endif /* GRAVITY_PLANNER_FFI_H */
