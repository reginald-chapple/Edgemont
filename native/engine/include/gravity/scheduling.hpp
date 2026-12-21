/// @file scheduling.hpp
/// @brief Flat Compressed Sparse Row (CSR) `ScheduleNetwork`, Kahn $O(V+E)$
/// cycle diagnostics, CPM forward/backward passes, QMC-PERT merge-bias
/// simulation (P50/P80/P95 & Criticality Index), RCPSP Serial/Parallel SGS,
/// independent period-by-period capacity verifier, and `K >= 2` comparative
/// schedule ranking.
///
/// @details
/// Subsystem Role:
///   Implements §8.1–§8.3 of the Mathematical Planning System Specification and
///   Phase 3 of `docs/FINAL_FORM.md`. Operates strictly on flat contiguous
///   indices (`uint32_t`) and IEEE 754 `Real` arrays for L1/L2-cache-linear
///   $10^4$-scenario QMC sweeps.
///
/// Arena Lifetime Contract:
///   - `ScheduleNetwork` holds non-owning `std::span` views backed by a caller's
///     `PermArena`, `EpochArena`, or `ScratchArena` buffer.
///   - All solvers take `ScratchArena scratch` **by value** so temporary work
///     arrays unwind automatically in zero instructions upon return.
///   - Zero `new`, `malloc`, or `std::vector` heap allocations occur anywhere
///     in the hot path.
///
/// IEEE 754 Invariants:
///   Compiled under `-fno-fast-math`. Critical-path detection uses a deterministic
///   tolerance `kFloatTol = 1e-9` on `total_float`.
#pragma once

#include "gravity/plan_core.hpp"
#include "gravity/qmc.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace gravity::plan {

/// @brief Precedence link relation between predecessor `u` and successor `v`.
enum class DepType : std::uint8_t {
    /// @brief Finish-to-Start: `ES[v] >= EF[u] + lag` (default).
    FS = 0,
    /// @brief Start-to-Start: `ES[v] >= ES[u] + lag`.
    SS = 1,
    /// @brief Finish-to-Finish: `EF[v] >= EF[u] + lag` (`ES[v] >= EF[u] + lag - d[v]`).
    FF = 2,
    /// @brief Start-to-Finish: `EF[v] >= ES[u] + lag` (`ES[v] >= ES[u] + lag - d[v]`).
    SF = 3,
};

/// @brief Flat precedence edge used to construct a CSR `ScheduleNetwork`.
struct ScheduleEdge {
    /// @brief Zero-based predecessor activity index (`0 <= from < num_activities`).
    std::uint32_t from = 0;
    /// @brief Zero-based successor activity index (`0 <= to < num_activities`).
    std::uint32_t to = 0;
    /// @brief Signed lag (positive = delay, negative = lead).
    Real lag = 0.0;
    /// @brief Precedence relationship type (FS/SS/FF/SF).
    DepType type = DepType::FS;
};

/// @brief Three-point Beta-PERT duration estimate `(optimistic <= likely <= pessimistic)`.
struct PertEstimate {
    /// @brief Optimistic duration `a >= 0`.
    Real optimistic = 0.0;
    /// @brief Most likely duration `m` (`a <= m <= b`).
    Real likely = 0.0;
    /// @brief Pessimistic duration `b >= m`.
    Real pessimistic = 0.0;

    /// @brief Returns the classical PERT expected duration `(a + 4m + b) / 6`.
    [[nodiscard]] constexpr Real pert_mean() const noexcept {
        return (optimistic + 4.0 * likely + pessimistic) / 6.0;
    }

    /// @brief Returns the classical PERT variance `((b - a) / 6)^2`.
    [[nodiscard]] constexpr Real pert_variance() const noexcept {
        const Real s = (pessimistic - optimistic) / 6.0;
        return s * s;
    }
};

/// @brief Flat Compressed Sparse Row (CSR) view of a precedence DAG.
///
/// @details
/// Forward CSR (`succ_offsets`, `succ_nodes`, `succ_lags`, `succ_types`) stores
/// outgoing edges per activity; reverse CSR (`pred_offsets`, `pred_nodes`,
/// `pred_lags`, `pred_types`) stores incoming edges so both forward and backward
/// CPM passes stream linearly through memory.
struct ScheduleNetwork {
    /// @brief Number of activities `V`.
    std::uint32_t num_activities = 0;
    /// @brief Number of precedence edges `E`.
    std::uint32_t num_edges = 0;

    /// @brief Forward CSR row offsets (length `V + 1`).
    std::span<const std::uint32_t> succ_offsets;
    /// @brief Forward CSR successor indices (length `E`).
    std::span<const std::uint32_t> succ_nodes;
    /// @brief Forward CSR edge lags (length `E`).
    std::span<const Real> succ_lags;
    /// @brief Forward CSR edge types (length `E`).
    std::span<const DepType> succ_types;

    /// @brief Reverse CSR row offsets (length `V + 1`).
    std::span<const std::uint32_t> pred_offsets;
    /// @brief Reverse CSR predecessor indices (length `E`).
    std::span<const std::uint32_t> pred_nodes;
    /// @brief Reverse CSR edge lags (length `E`).
    std::span<const Real> pred_lags;
    /// @brief Reverse CSR edge types (length `E`).
    std::span<const DepType> pred_types;
};

/// @brief Builds a flat forward + reverse CSR `ScheduleNetwork` inside `arena`.
///
/// @param num_activities Number of activities `V`.
/// @param edges          Flat edge list of length `E`.
/// @param arena          Destination arena owning the CSR arrays.
/// @return `ScheduleNetwork` view, or `PlanError` on invalid bounds / arena exhaustion.
[[nodiscard]] PlanResult<ScheduleNetwork> build_schedule_network(
    std::uint32_t num_activities,
    std::span<const ScheduleEdge> edges,
    ScratchArena& arena) noexcept;

/// @brief Result of Kahn's topological sort, including cycle-member diagnostics.
struct TopoSortResult {
    /// @brief True iff the graph is a valid DAG (zero cycles).
    bool is_acyclic = false;
    /// @brief Number of valid topological entries written to `topo_order`.
    std::uint32_t sorted_count = 0;
    /// @brief Number of cycle/downstream-blocked nodes written to `cycle_nodes`.
    std::uint32_t cycle_count = 0;
};

/// @brief Runs Kahn's $O(V + E)$ topological sort on `net`.
///
/// @details
/// If the graph is acyclic, writes all `V` activity indices in valid topological
/// order to `topo_order`. If a cycle exists, writes every node with residual
/// in-degree > 0 to `cycle_nodes` (satisfying TEST_MAP S2) and sets `is_acyclic = false`.
[[nodiscard]] PlanResult<TopoSortResult> kahn_topological_sort(
    const ScheduleNetwork& net,
    std::span<std::uint32_t> topo_order,
    std::span<std::uint32_t> cycle_nodes,
    ScratchArena scratch) noexcept;

/// @brief Caller-owned output buffers for deterministic CPM analysis (§8.1).
struct CpmOutput {
    /// @brief Earliest start time per activity (length `V`).
    std::span<Real> es;
    /// @brief Earliest finish time per activity (length `V`).
    std::span<Real> ef;
    /// @brief Latest start time per activity (length `V`).
    std::span<Real> ls;
    /// @brief Latest finish time per activity (length `V`).
    std::span<Real> lf;
    /// @brief Total float `ls[i] - es[i]` per activity (length `V`).
    std::span<Real> total_float;
    /// @brief Free float per activity (length `V`, optional: may be empty).
    std::span<Real> free_float;
    /// @brief Critical-path indicator (`1` if `|total_float[i]| <= 1e-9`, else `0`; length `V`).
    std::span<std::uint8_t> is_critical;
    /// @brief Resulting minimum project makespan `max(ef)`.
    Real makespan = 0.0;
    /// @brief Number of cycle-blocked nodes written to `cycle_nodes` if cyclic.
    std::uint32_t cycle_count = 0;
};

/// @brief Runs forward and backward CPM passes on `net` with deterministic `durations`.
///
/// @param net         Valid CSR schedule network.
/// @param durations   Non-negative duration per activity (length `V`).
/// @param out         Caller-owned output spans (each of length `V`).
/// @param cycle_nodes Optional span (length `V`) populated with cycle members if cyclic.
/// @param scratch     Pass-by-value scratch arena (auto-unwinds on return).
/// @return `PlanResult<void>` — returns `PlanErrorCode::CyclicDependencyGraph`
///         if cyclic (after populating `cycle_nodes` and `out.cycle_count`).
[[nodiscard]] PlanResult<void> solve_cpm(
    const ScheduleNetwork& net,
    std::span<const Real> durations,
    CpmOutput& out,
    std::span<std::uint32_t> cycle_nodes,
    ScratchArena scratch) noexcept;

/// @brief Configuration for QMC-PERT merge-bias simulation (§8.2).
struct QmcPertConfig {
    /// @brief Log2 of the number of Owen-scrambled Sobol scenarios (`2^log2_samples`).
    /// Default 14 (`16,384` scenarios) matches `proofs/fixtures/scheduling_8.json`.
    std::uint32_t log2_samples = 14;
    /// @brief Explicit 64-bit seed for deterministic RQMC Owen scrambling.
    std::uint64_t seed = 20261210ULL;
};

/// @brief Summary statistics from a QMC-PERT schedule simulation (§8.2).
struct QmcPertSummary {
    /// @brief Classical deterministic PERT makespan computed from `pert_mean()` durations.
    Real pert_deterministic_makespan = 0.0;
    /// @brief RQMC expected makespan $\mathbb{E}[T_{\text{makespan}}]$.
    Real mean_makespan = 0.0;
    /// @brief RQMC unbiased sample variance of makespan.
    Real var_makespan = 0.0;
    /// @brief Merge-event bias `mean_makespan - pert_deterministic_makespan` ($\ge 0$).
    Real merge_bias = 0.0;
    /// @brief 50th percentile (median) completion time.
    Real p50 = 0.0;
    /// @brief 80th percentile completion time.
    Real p80 = 0.0;
    /// @brief 95th percentile completion time.
    Real p95 = 0.0;
    /// @brief Number of scenarios actually evaluated (`2^log2_samples`).
    std::uint32_t num_samples = 0;
};

/// @brief Runs Owen-scrambled Sobol QMC-PERT simulation across `net` to capture
/// MacCrimmon-Ryavec merge-event bias, P50/P80/P95 quantiles, and per-activity
/// Criticality Index (`criticality_index[i] in [0, 1]`).
[[nodiscard]] PlanResult<QmcPertSummary> simulate_qmc_pert(
    const ScheduleNetwork& net,
    std::span<const PertEstimate> estimates,
    const QmcPertConfig& cfg,
    std::span<Real> criticality_index,
    ScratchArena scratch) noexcept;

/// @brief Scheduling generation scheme selection for RCPSP (§8.3).
enum class RcpspScheme : std::uint8_t {
    /// @brief Activity-incrementing Serial SGS (guaranteed active schedule).
    SerialSgs = 0,
    /// @brief Time-incrementing Parallel SGS (guaranteed non-delay schedule).
    ParallelSgs = 1,
};

/// @brief Problem inputs for discrete-time Resource-Constrained Project Scheduling
/// (RCPSP, §8.3) with renewable resource capacities `R_k`.
struct RcpspProblem {
    /// @brief Precedence DAG (`ScheduleNetwork` with `V` activities).
    ScheduleNetwork network;
    /// @brief Integer period durations per activity (length `V`, each `>= 0`).
    std::span<const std::uint32_t> durations;
    /// @brief Number of renewable resource types `K_res`.
    std::uint32_t num_resources = 0;
    /// @brief Per-period renewable capacity `R_k` for each resource `k` (length `K_res`).
    std::span<const std::uint32_t> capacities;
    /// @brief Flat row-major demand matrix `demands[i * K_res + k]` (length `V * K_res`).
    std::span<const std::uint32_t> demands;
    /// @brief Optional caller-supplied activity priority list (lower index = higher
    ///        priority; if empty, uses deterministic topological order).
    std::span<const std::uint32_t> priority_order;
    /// @brief Horizon upper bound in periods (if 0, defaults to `sum(durations) + 1`).
    std::uint32_t max_horizon = 0;
};

/// @brief Output of an RCPSP Serial or Parallel SGS solve.
struct RcpspResult {
    /// @brief Resulting resource-feasible makespan in discrete periods.
    std::uint32_t makespan = 0;
    /// @brief True iff the independent capacity & precedence verifier passed.
    bool verified_feasible = false;
};

/// @brief Solves an RCPSP instance using either Serial SGS or Parallel SGS and
/// writes integer start/finish times to `start_times` and `finish_times` (length `V`).
[[nodiscard]] PlanResult<RcpspResult> solve_rcpsp(
    const RcpspProblem& prob,
    RcpspScheme scheme,
    std::span<std::uint32_t> start_times,
    std::span<std::uint32_t> finish_times,
    ScratchArena scratch) noexcept;

/// @brief Independent, solver-agnostic verifier checking both precedence
/// constraints and period-by-period renewable resource capacities
/// $\sum_{i \in \text{active}(t)} r_{ik} \le R_k$ for every period $t \in [0, T)$
/// and resource $k$ (TEST_MAP S4).
[[nodiscard]] bool verify_rcpsp_schedule(
    const RcpspProblem& prob,
    std::span<const std::uint32_t> start_times,
    std::span<const std::uint32_t> finish_times) noexcept;

/// @brief Candidate schedule metrics submitted for `K >= 2` comparative ranking (§2.3).
struct ScheduleCandidateMetrics {
    /// @brief Caller-assigned candidate identifier.
    std::uint64_t candidate_id = 0;
    /// @brief RQMC P50 makespan.
    Real p50 = 0.0;
    /// @brief RQMC P80 makespan.
    Real p80 = 0.0;
    /// @brief RQMC P95 makespan.
    Real p95 = 0.0;
    /// @brief Expected makespan.
    Real mean_makespan = 0.0;
    /// @brief Expected total resource cost.
    Real total_cost = 0.0;
    /// @brief Whether all hard constraints (precedence + capacity + budget) passed.
    bool feasible = false;
};

/// @brief Ranked output entry produced by `rank_schedule_candidates`.
struct RankedScheduleCandidate {
    /// @brief Candidate identifier copied from input.
    std::uint64_t candidate_id = 0;
    /// @brief Composite lower-is-better score (`w_p80 * p80 + w_p95 * p95 + w_cost * cost`).
    Real composite_score = 0.0;
    /// @brief 1-based rank (`1` = best feasible candidate).
    std::uint32_t rank = 0;
    /// @brief Feasibility flag copied from input.
    bool feasible = false;
};

/// @brief Ranks `K >= 2` schedule candidates using weighted P80, P95, and cost
/// scores while enforcing the hard-constraint firewall (feasible plans always
/// precede infeasible plans) and rejecting `K < 2` with
/// `PlanErrorCode::InsufficientAlternativesForComparison`.
[[nodiscard]] PlanResult<void> rank_schedule_candidates(
    std::span<const ScheduleCandidateMetrics> candidates,
    Real weight_p80,
    Real weight_p95,
    Real weight_cost,
    std::span<RankedScheduleCandidate> out_ranked) noexcept;

}  // namespace gravity::plan
