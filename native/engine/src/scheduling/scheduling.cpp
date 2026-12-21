/// @file scheduling.cpp
/// @brief Implementation of flat CSR `ScheduleNetwork`, Kahn topological sort
/// with cycle diagnostics, CPM forward/backward passes, QMC-PERT merge-bias
/// simulation, RCPSP Serial & Parallel SGS, independent capacity verification,
/// and `K >= 2` comparative schedule ranking.
///
/// @details
/// Zero heap allocations occur anywhere in this translation unit. All temporary
/// queues, in-degree counters, scenario durations, and resource-usage profiles
/// are allocated from the caller's pass-by-value `ScratchArena`.
#include "gravity/scheduling.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace gravity::plan {

namespace {

/// @brief Deterministic tolerance for zero-float critical-path classification.
constexpr Real kFloatTol = 1e-9;

/// @brief Computes the forward earliest-start lower bound imposed on successor `v`
/// by edge `(u -> v, type, lag)` given `es[u]`, `ef[u]`, and `dur[v]`.
[[nodiscard]] inline Real forward_edge_bound(Real es_u, Real ef_u, Real dur_v,
                                             DepType type, Real lag) noexcept {
    switch (type) {
        case DepType::FS:
            return ef_u + lag;
        case DepType::SS:
            return es_u + lag;
        case DepType::FF:
            return ef_u + lag - dur_v;
        case DepType::SF:
            return es_u + lag - dur_v;
    }
    return ef_u + lag;
}

/// @brief Computes the backward latest-finish upper bound imposed on predecessor `u`
/// by edge `(u -> v, type, lag)` given `ls[v]`, `lf[v]`, and `dur[u]`.
[[nodiscard]] inline Real backward_edge_bound(Real ls_v, Real lf_v, Real dur_u,
                                              DepType type, Real lag) noexcept {
    switch (type) {
        case DepType::FS:
            return ls_v - lag;
        case DepType::SS:
            return ls_v - lag + dur_u;
        case DepType::FF:
            return lf_v - lag;
        case DepType::SF:
            return lf_v - lag + dur_u;
    }
    return ls_v - lag;
}

/// @brief Runs forward + backward CPM on an already-sorted topological order.
/// Used by both deterministic `solve_cpm` and every QMC-PERT scenario sweep.
inline Real run_cpm_passes(const ScheduleNetwork& net,
                           std::span<const std::uint32_t> topo,
                           std::span<const Real> durations,
                           std::span<Real> es,
                           std::span<Real> ef,
                           std::span<Real> ls,
                           std::span<Real> lf) noexcept {
    const std::uint32_t n = net.num_activities;

    // Forward pass: earliest start and finish.
    Real makespan = 0.0;
    for (std::uint32_t idx = 0; idx < n; ++idx) {
        const std::uint32_t v = topo[idx];
        Real earliest = 0.0;
        const std::uint32_t p_begin = net.pred_offsets[v];
        const std::uint32_t p_end = net.pred_offsets[v + 1U];
        for (std::uint32_t e = p_begin; e < p_end; ++e) {
            const std::uint32_t u = net.pred_nodes[e];
            const Real bound = forward_edge_bound(es[u], ef[u], durations[v],
                                                  net.pred_types[e], net.pred_lags[e]);
            if (bound > earliest) {
                earliest = bound;
            }
        }
        es[v] = earliest;
        ef[v] = earliest + durations[v];
        if (ef[v] > makespan) {
            makespan = ef[v];
        }
    }

    // Backward pass: latest finish and start.
    for (std::uint32_t rev = n; rev > 0; --rev) {
        const std::uint32_t u = topo[rev - 1U];
        Real latest_fin = makespan;
        const std::uint32_t s_begin = net.succ_offsets[u];
        const std::uint32_t s_end = net.succ_offsets[u + 1U];
        for (std::uint32_t e = s_begin; e < s_end; ++e) {
            const std::uint32_t v = net.succ_nodes[e];
            const Real bound = backward_edge_bound(ls[v], lf[v], durations[u],
                                                   net.succ_types[e], net.succ_lags[e]);
            if (bound < latest_fin) {
                latest_fin = bound;
            }
        }
        lf[u] = latest_fin;
        ls[u] = latest_fin - durations[u];
    }

    return makespan;
}

/// @brief Computes linear-interpolated empirical quantile `q in [0, 1]` from a
/// pre-sorted non-empty slice of samples.
[[nodiscard]] inline Real sorted_quantile(std::span<const Real> sorted, Real q) noexcept {
    if (sorted.empty()) {
        return 0.0;
    }
    const std::size_t n = sorted.size();
    if (n == 1U) {
        return sorted[0];
    }
    const Real pos = std::clamp(q, 0.0, 1.0) * static_cast<Real>(n - 1uz);
    const auto lo = static_cast<std::size_t>(std::floor(pos));
    const std::size_t hi = std::min(lo + 1uz, n - 1uz);
    const Real frac = pos - static_cast<Real>(lo);
    return sorted[lo] * (1.0 - frac) + sorted[hi] * frac;
}

}  // namespace

// ============================================================================
// 1. Flat CSR ScheduleNetwork Builder
// ============================================================================

PlanResult<ScheduleNetwork> build_schedule_network(
    std::uint32_t num_activities,
    std::span<const ScheduleEdge> edges,
    ScratchArena& arena) noexcept {
    if (num_activities == 0U ||
        edges.size() > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max())) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="build_schedule_network requires num_activities >= 1 and edges <= UINT32_MAX",
            .diagnostic_value=0.0,
        });
    }
    for (const auto& e : edges) {
        if (e.from >= num_activities || e.to >= num_activities) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::DimensionMismatch,
                .context="ScheduleEdge endpoint out of activity bounds",
                .diagnostic_value=static_cast<Real>(std::max(e.from, e.to)),
            });
        }
        if (!std::isfinite(e.lag)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="ScheduleEdge lag must be finite",
                .diagnostic_value=e.lag,
            });
        }
    }

    const std::size_t v_plus_1 = static_cast<std::size_t>(num_activities) + 1U;
    const std::size_t m = edges.size();

    auto succ_off = arena.allocate<std::uint32_t>(v_plus_1);
    auto pred_off = arena.allocate<std::uint32_t>(v_plus_1);
    auto out_cursor = arena.allocate<std::uint32_t>(num_activities);
    auto in_cursor = arena.allocate<std::uint32_t>(num_activities);
    if (!succ_off || !pred_off || !out_cursor || !in_cursor) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="build_schedule_network exhausted arena for CSR offsets",
            .diagnostic_value=static_cast<Real>(v_plus_1),
        });
    }

    std::span<std::uint32_t> succ_nd{};
    std::span<Real> succ_lg{};
    std::span<DepType> succ_tp{};
    std::span<std::uint32_t> pred_nd{};
    std::span<Real> pred_lg{};
    std::span<DepType> pred_tp{};

    if (m > 0U) {
        auto r_sn = arena.allocate<std::uint32_t>(m);
        auto r_sl = arena.allocate<Real>(m);
        auto r_st = arena.allocate<DepType>(m);
        auto r_pn = arena.allocate<std::uint32_t>(m);
        auto r_pl = arena.allocate<Real>(m);
        auto r_pt = arena.allocate<DepType>(m);
        if (!r_sn || !r_sl || !r_st || !r_pn || !r_pl || !r_pt) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::ArenaExhausted,
                .context="build_schedule_network exhausted arena for CSR edges",
                .diagnostic_value=static_cast<Real>(m),
            });
        }
        succ_nd = *r_sn;
        succ_lg = *r_sl;
        succ_tp = *r_st;
        pred_nd = *r_pn;
        pred_lg = *r_pl;
        pred_tp = *r_pt;
    }

    std::ranges::fill(*succ_off, 0U);
    std::ranges::fill(*pred_off, 0U);

    // Count outgoing and incoming degrees.
    for (const auto& e : edges) {
        ++(*succ_off)[e.from + 1U];
        ++(*pred_off)[e.to + 1U];
    }
    // Prefix sums yield CSR row offsets.
    for (std::uint32_t i = 0; i < num_activities; ++i) {
        (*succ_off)[i + 1U] += (*succ_off)[i];
        (*pred_off)[i + 1U] += (*pred_off)[i];
        (*out_cursor)[i] = (*succ_off)[i];
        (*in_cursor)[i] = (*pred_off)[i];
    }

    // Scatter edges into forward and reverse CSR arrays.
    for (const auto& e : edges) {
        const std::uint32_t pos_out = (*out_cursor)[e.from]++;
        succ_nd[pos_out] = e.to;
        succ_lg[pos_out] = e.lag;
        succ_tp[pos_out] = e.type;

        const std::uint32_t pos_in = (*in_cursor)[e.to]++;
        pred_nd[pos_in] = e.from;
        pred_lg[pos_in] = e.lag;
        pred_tp[pos_in] = e.type;
    }

    ScheduleNetwork net{};
    net.num_activities = num_activities;
    net.num_edges = static_cast<std::uint32_t>(m);
    net.succ_offsets = *succ_off;
    net.succ_nodes = succ_nd;
    net.succ_lags = succ_lg;
    net.succ_types = succ_tp;
    net.pred_offsets = *pred_off;
    net.pred_nodes = pred_nd;
    net.pred_lags = pred_lg;
    net.pred_types = pred_tp;
    return net;
}

// ============================================================================
// 2. Kahn O(V + E) Topological Sort with Cycle Member Diagnostics
// ============================================================================

PlanResult<TopoSortResult> kahn_topological_sort(
    const ScheduleNetwork& net,
    std::span<std::uint32_t> topo_order,
    std::span<std::uint32_t> cycle_nodes,
    ScratchArena scratch) noexcept {
    const std::uint32_t n = net.num_activities;
    if (n == 0U || topo_order.size() < n) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="kahn_topological_sort requires topo_order.size() >= num_activities",
            .diagnostic_value=static_cast<Real>(n),
        });
    }

    auto in_deg_res = scratch.allocate<std::uint32_t>(n);
    auto queue_res = scratch.allocate<std::uint32_t>(n);
    if (!in_deg_res || !queue_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="kahn_topological_sort exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(n),
        });
    }
    auto in_deg = *in_deg_res;
    auto queue = *queue_res;

    std::uint32_t q_head = 0U;
    std::uint32_t q_tail = 0U;
    for (std::uint32_t v = 0; v < n; ++v) {
        const std::uint32_t deg = net.pred_offsets[v + 1U] - net.pred_offsets[v];
        in_deg[v] = deg;
        if (deg == 0U) {
            queue[q_tail++] = v;
        }
    }

    std::uint32_t sorted = 0U;
    while (q_head < q_tail) {
        const std::uint32_t u = queue[q_head++];
        topo_order[sorted++] = u;

        const std::uint32_t s_begin = net.succ_offsets[u];
        const std::uint32_t s_end = net.succ_offsets[u + 1U];
        for (std::uint32_t e = s_begin; e < s_end; ++e) {
            const std::uint32_t v = net.succ_nodes[e];
            if (--in_deg[v] == 0U) {
                queue[q_tail++] = v;
            }
        }
    }

    TopoSortResult res{};
    res.sorted_count = sorted;
    if (sorted == n) {
        res.is_acyclic = true;
        res.cycle_count = 0U;
        return res;
    }

    // Collect every node trapped by a cycle (residual in-degree > 0).
    res.is_acyclic = false;
    std::uint32_t c_count = 0U;
    for (std::uint32_t v = 0; v < n; ++v) {
        if (in_deg[v] > 0U) {
            if (c_count < cycle_nodes.size()) {
                cycle_nodes[c_count] = v;
            }
            ++c_count;
        }
    }
    res.cycle_count = c_count;
    return res;
}

// ============================================================================
// 3. Critical Path Method (CPM) Forward/Backward Passes (§8.1)
// ============================================================================

PlanResult<void> solve_cpm(
    const ScheduleNetwork& net,
    std::span<const Real> durations,
    CpmOutput& out,
    std::span<std::uint32_t> cycle_nodes,
    ScratchArena scratch) noexcept {
    const std::uint32_t n = net.num_activities;
    if (n == 0U || durations.size() != n || out.es.size() < n || out.ef.size() < n ||
        out.ls.size() < n || out.lf.size() < n || out.total_float.size() < n ||
        out.is_critical.size() < n) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="solve_cpm output buffers must have length >= num_activities",
            .diagnostic_value=static_cast<Real>(n),
        });
    }
    for (std::uint32_t i = 0; i < n; ++i) {
        if (!std::isfinite(durations[i]) || durations[i] < 0.0) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="solve_cpm durations must be finite and non-negative",
                .diagnostic_value=durations[i],
            });
        }
    }

    auto topo_res = scratch.allocate<std::uint32_t>(n);
    if (!topo_res) {
        return std::unexpected(topo_res.error());
    }

    const auto sort_res = kahn_topological_sort(net, *topo_res, cycle_nodes, scratch);
    if (!sort_res.has_value()) {
        return std::unexpected(sort_res.error());
    }
    if (!sort_res->is_acyclic) {
        out.cycle_count = sort_res->cycle_count;
        return std::unexpected(PlanError{
            .code=PlanErrorCode::CyclicDependencyGraph,
            .context="CPM precedence graph contains a cycle",
            .diagnostic_value=static_cast<Real>(sort_res->cycle_count),
        });
    }

    out.cycle_count = 0U;
    out.makespan = run_cpm_passes(net, *topo_res, durations, out.es, out.ef, out.ls, out.lf);

    for (std::uint32_t i = 0; i < n; ++i) {
        const Real tf = out.ls[i] - out.es[i];
        // Clamp tiny negative floating-point rounding residuals (-1e-16) to 0.0.
        out.total_float[i] = (tf < 0.0 && tf > -kFloatTol) ? 0.0 : tf;
        out.is_critical[i] = (std::abs(out.total_float[i]) <= kFloatTol) ? 1U : 0U;

        if (out.free_float.size() >= n) {
            Real min_succ_es = out.makespan;
            const std::uint32_t s_begin = net.succ_offsets[i];
            const std::uint32_t s_end = net.succ_offsets[i + 1U];
            if (s_begin < s_end) {
                min_succ_es = std::numeric_limits<Real>::infinity();
                for (std::uint32_t e = s_begin; e < s_end; ++e) {
                    const std::uint32_t v = net.succ_nodes[e];
                    const Real candidate = out.es[v] - net.succ_lags[e];
                    if (candidate < min_succ_es) {
                        min_succ_es = candidate;
                    }
                }
            }
            const Real ff = min_succ_es - out.ef[i];
            out.free_float[i] = ff < 0.0 ? 0.0 : ff;
        }
    }
    return {};
}

// ============================================================================
// 4. QMC-PERT Merge-Bias Simulation (§8.2)
// ============================================================================

PlanResult<QmcPertSummary> simulate_qmc_pert(
    const ScheduleNetwork& net,
    std::span<const PertEstimate> estimates,
    const QmcPertConfig& cfg,
    std::span<Real> criticality_index,
    ScratchArena scratch) noexcept {
    const std::uint32_t n = net.num_activities;
    if (n == 0U || estimates.size() != n || criticality_index.size() < n ||
        cfg.log2_samples == 0U || cfg.log2_samples > 20U) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="simulate_qmc_pert invalid network, estimates, or log2_samples",
            .diagnostic_value=static_cast<Real>(cfg.log2_samples),
        });
    }

    for (const auto& est : estimates) {
        if (!std::isfinite(est.optimistic) || !std::isfinite(est.likely) ||
            !std::isfinite(est.pessimistic) || est.optimistic < 0.0 ||
            est.optimistic > est.likely || est.likely > est.pessimistic) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="PertEstimate must satisfy 0 <= optimistic <= likely <= pessimistic",
                .diagnostic_value=est.likely,
            });
        }
    }

    const std::uint32_t num_samples = 1U << cfg.log2_samples;

    auto topo_res = scratch.allocate<std::uint32_t>(n);
    auto dur_res = scratch.allocate<Real>(n);
    auto es_res = scratch.allocate<Real>(n);
    auto ef_res = scratch.allocate<Real>(n);
    auto ls_res = scratch.allocate<Real>(n);
    auto lf_res = scratch.allocate<Real>(n);
    auto crit_res = scratch.allocate<std::uint32_t>(n);
    auto ms_res = scratch.allocate<Real>(num_samples);
    if (!topo_res || !dur_res || !es_res || !ef_res || !ls_res || !lf_res ||
        !crit_res || !ms_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="simulate_qmc_pert exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(num_samples),
        });
    }

    const auto sort_res = kahn_topological_sort(net, *topo_res, {}, scratch);
    if (!sort_res.has_value()) {
        return std::unexpected(sort_res.error());
    }
    if (!sort_res->is_acyclic) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::CyclicDependencyGraph,
            .context="QMC-PERT precedence graph contains a cycle",
            .diagnostic_value=static_cast<Real>(sort_res->cycle_count),
        });
    }

    auto dur = *dur_res;
    auto es = *es_res;
    auto ef = *ef_res;
    auto ls = *ls_res;
    auto lf = *lf_res;
    auto crit_counts = *crit_res;
    auto makespans = *ms_res;

    // Baseline classical deterministic PERT pass using `(a + 4m + b) / 6`.
    for (std::uint32_t i = 0; i < n; ++i) {
        dur[i] = estimates[i].pert_mean();
        crit_counts[i] = 0U;
    }
    const Real pert_det = run_cpm_passes(net, *topo_res, dur, es, ef, ls, lf);

    // Owen-scrambled Joe-Kuo Sobol RQMC sweep with Welford online mean/variance.
    ScrambledSobolGenerator sobol(cfg.seed);
    Real mean_acc = 0.0;
    Real m2_acc = 0.0;

    for (std::uint32_t s = 0; s < num_samples; ++s) {
        for (std::uint32_t i = 0; i < n; ++i) {
            const Real u = sobol.point(s, i);
            dur[i] = pert_beta_inv(u, estimates[i].optimistic,
                                   estimates[i].likely, estimates[i].pessimistic);
        }
        const Real ms = run_cpm_passes(net, *topo_res, dur, es, ef, ls, lf);
        makespans[s] = ms;

        // Welford recurrence prevents catastrophic cancellation in variance.
        const Real delta = ms - mean_acc;
        mean_acc += delta / static_cast<Real>(s + 1U);
        const Real delta2 = ms - mean_acc;
        m2_acc += delta * delta2;

        // Accumulate Criticality Index (zero total float in this scenario).
        for (std::uint32_t i = 0; i < n; ++i) {
            if (std::abs(ls[i] - es[i]) <= kFloatTol) {
                ++crit_counts[i];
            }
        }
    }

    const Real inv_s = 1.0 / static_cast<Real>(num_samples);
    for (std::uint32_t i = 0; i < n; ++i) {
        criticality_index[i] = static_cast<Real>(crit_counts[i]) * inv_s;
    }

    // Sort makespans in-place inside ScratchArena to extract P50 / P80 / P95.
    std::ranges::sort(makespans);

    QmcPertSummary summary{};
    summary.pert_deterministic_makespan = pert_det;
    summary.mean_makespan = mean_acc;
    summary.var_makespan = num_samples > 1U ? (m2_acc / static_cast<Real>(num_samples - 1U)) : 0.0;
    summary.merge_bias = mean_acc - pert_det;
    summary.p50 = sorted_quantile(makespans, 0.50);
    summary.p80 = sorted_quantile(makespans, 0.80);
    summary.p95 = sorted_quantile(makespans, 0.95);
    summary.num_samples = num_samples;
    return summary;
}

// ============================================================================
// 5. RCPSP Serial & Parallel SGS + Independent Capacity Verifier (§8.3)
// ============================================================================

PlanResult<RcpspResult> solve_rcpsp(
    const RcpspProblem& prob,
    RcpspScheme scheme,
    std::span<std::uint32_t> start_times,
    std::span<std::uint32_t> finish_times,
    ScratchArena scratch) noexcept {
    const std::uint32_t n = prob.network.num_activities;
    const std::uint32_t k_res = prob.num_resources;
    if (n == 0U ||
        (k_res > 0U && static_cast<std::size_t>(n) > (std::numeric_limits<std::size_t>::max() / k_res)) ||
        prob.durations.size() != n || start_times.size() < n ||
        finish_times.size() < n || prob.capacities.size() != k_res ||
        prob.demands.size() != static_cast<std::size_t>(n) * k_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="solve_rcpsp input/output dimensions mismatch",
            .diagnostic_value=static_cast<Real>(n),
        });
    }

    // Validate no single activity exceeds per-period renewable capacity R_k.
    std::uint64_t sum_dur = 0;
    for (std::uint32_t i = 0; i < n; ++i) {
        sum_dur += prob.durations[i];
        for (std::uint32_t k = 0; k < k_res; ++k) {
            if (prob.demands[static_cast<std::size_t>(i) * k_res + k] > prob.capacities[k]) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::HardConstraintViolation,
                    .context="Activity resource demand exceeds renewable capacity R_k",
                    .diagnostic_value=static_cast<Real>(i),
                });
            }
        }
    }

    if (prob.max_horizon == 0U &&
        (sum_dur >= static_cast<std::uint64_t>(std::numeric_limits<std::uint32_t>::max()))) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="solve_rcpsp sum of durations overflows uint32_t horizon",
            .diagnostic_value=static_cast<Real>(sum_dur),
        });
    }
    const std::uint32_t horizon =
        prob.max_horizon > 0U ? prob.max_horizon : static_cast<std::uint32_t>(sum_dur + 1ULL);

    auto topo_res = scratch.allocate<std::uint32_t>(n);
    auto sched_res = scratch.allocate<std::uint8_t>(n);
    auto prio_res = scratch.allocate<std::uint32_t>(n);
    if (!topo_res || !sched_res || !prio_res) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::ArenaExhausted,
            .context="solve_rcpsp exhausted scratch arena",
            .diagnostic_value=static_cast<Real>(n),
        });
    }

    std::span<std::uint32_t> usage{};
    if (k_res > 0U && horizon > 0U) {
        if (static_cast<std::size_t>(horizon) > (std::numeric_limits<std::size_t>::max() / k_res)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::ArenaExhausted,
                .context="solve_rcpsp usage matrix size overflow",
                .diagnostic_value=static_cast<Real>(horizon),
            });
        }
        auto usage_res =
            scratch.allocate<std::uint32_t>(static_cast<std::size_t>(horizon) * k_res);
        if (!usage_res) {
            return std::unexpected(usage_res.error());
        }
        usage = *usage_res;
        std::ranges::fill(usage, 0U);
    }

    auto topo = *topo_res;
    auto scheduled = *sched_res;
    auto prio_rank = *prio_res;

    const auto sort_res = kahn_topological_sort(prob.network, topo, {}, scratch);
    if (!sort_res.has_value()) {
        return std::unexpected(sort_res.error());
    }
    if (!sort_res->is_acyclic) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::CyclicDependencyGraph,
            .context="RCPSP precedence graph contains a cycle",
            .diagnostic_value=static_cast<Real>(sort_res->cycle_count),
        });
    }

    std::ranges::fill(scheduled, static_cast<std::uint8_t>(0U));

    if (prob.priority_order.size() == n) {
        for (std::uint32_t r = 0; r < n; ++r) {
            const std::uint32_t act = prob.priority_order[r];
            if (act >= n) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::DimensionMismatch,
                    .context="RCPSP priority_order contains out-of-range activity index",
                    .diagnostic_value=static_cast<Real>(act),
                });
            }
            prio_rank[act] = r;
        }
    } else {
        for (std::uint32_t r = 0; r < n; ++r) {
            prio_rank[topo[r]] = r;
        }
    }

    auto fits_at = [&](std::uint32_t act, std::uint32_t t0) noexcept -> bool {
        const std::uint32_t dur = prob.durations[act];
        if (t0 + dur > horizon) {
            return false;
        }
        for (std::uint32_t t = t0; t < t0 + dur; ++t) {
            const std::size_t row = static_cast<std::size_t>(t) * k_res;
            for (std::uint32_t k = 0; k < k_res; ++k) {
                if (usage[row + k] + prob.demands[static_cast<std::size_t>(act) * k_res + k] >
                    prob.capacities[k]) {
                    return false;
                }
            }
        }
        return true;
    };

    auto commit_at = [&](std::uint32_t act, std::uint32_t t0) noexcept {
        const std::uint32_t dur = prob.durations[act];
        start_times[act] = t0;
        finish_times[act] = t0 + dur;
        scheduled[act] = 1U;
        for (std::uint32_t t = t0; t < t0 + dur; ++t) {
            const std::size_t row = static_cast<std::size_t>(t) * k_res;
            for (std::uint32_t k = 0; k < k_res; ++k) {
                usage[row + k] += prob.demands[static_cast<std::size_t>(act) * k_res + k];
            }
        }
    };

    auto preds_done = [&](std::uint32_t act, std::uint32_t& earliest_prec) noexcept -> bool {
        earliest_prec = 0U;
        const std::uint32_t p_begin = prob.network.pred_offsets[act];
        const std::uint32_t p_end = prob.network.pred_offsets[act + 1U];
        for (std::uint32_t e = p_begin; e < p_end; ++e) {
            const std::uint32_t u = prob.network.pred_nodes[e];
            if (!scheduled[u]) {
                return false;
            }
            if (finish_times[u] > earliest_prec) {
                earliest_prec = finish_times[u];
            }
        }
        return true;
    };

    std::uint32_t scheduled_count = 0U;

    if (scheme == RcpspScheme::SerialSgs) {
        // Serial SGS: activity-incrementing, schedules highest-priority eligible
        // activity at its earliest precedence- and resource-feasible start time.
        while (scheduled_count < n) {
            std::uint32_t best_act = n;
            std::uint32_t best_rank = std::numeric_limits<std::uint32_t>::max();
            std::uint32_t best_es = 0U;

            for (std::uint32_t i = 0; i < n; ++i) {
                if (scheduled[i]) {
                    continue;
                }
                std::uint32_t es_prec = 0U;
                if (preds_done(i, es_prec) && prio_rank[i] < best_rank) {
                    best_rank = prio_rank[i];
                    best_act = i;
                    best_es = es_prec;
                }
            }
            if (best_act == n) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::HardConstraintViolation,
                    .context="Serial SGS found no eligible activity",
                    .diagnostic_value=static_cast<Real>(scheduled_count),
                });
            }

            std::uint32_t t = best_es;
            while (t <= horizon && !fits_at(best_act, t)) {
                ++t;
            }
            if (t + prob.durations[best_act] > horizon) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::HardConstraintViolation,
                    .context="Serial SGS exceeded horizon bound",
                    .diagnostic_value=static_cast<Real>(horizon),
                });
            }
            commit_at(best_act, t);
            ++scheduled_count;
        }
    } else {
        // Parallel SGS: time-incrementing, schedules all resource-feasible eligible
        // activities at clock `t` in priority order before advancing `t`.
        std::uint32_t t = 0U;
        while (scheduled_count < n) {
            if (t > horizon) {
                return std::unexpected(PlanError{
                    .code=PlanErrorCode::HardConstraintViolation,
                    .context="Parallel SGS exceeded horizon bound",
                    .diagnostic_value=static_cast<Real>(horizon),
                });
            }
            bool progressed = true;
            while (progressed) {
                progressed = false;
                std::uint32_t best_act = n;
                std::uint32_t best_rank = std::numeric_limits<std::uint32_t>::max();

                for (std::uint32_t i = 0; i < n; ++i) {
                    if (scheduled[i]) {
                        continue;
                    }
                    std::uint32_t es_prec = 0U;
                    if (preds_done(i, es_prec) && es_prec <= t && fits_at(i, t) &&
                        prio_rank[i] < best_rank) {
                        best_rank = prio_rank[i];
                        best_act = i;
                    }
                }
                if (best_act < n) {
                    commit_at(best_act, t);
                    ++scheduled_count;
                    progressed = true;
                }
            }
            if (scheduled_count < n) {
                std::uint32_t next_t = horizon + 1U;
                for (std::uint32_t i = 0; i < n; ++i) {
                    if (scheduled[i] && finish_times[i] > t && finish_times[i] < next_t) {
                        next_t = finish_times[i];
                    }
                }
                t = (next_t <= horizon) ? next_t : (t + 1U);
            }
        }
    }

    std::uint32_t makespan = 0U;
    for (std::uint32_t i = 0; i < n; ++i) {
        if (finish_times[i] > makespan) {
            makespan = finish_times[i];
        }
    }

    RcpspResult res{};
    res.makespan = makespan;
    res.verified_feasible = verify_rcpsp_schedule(prob, start_times, finish_times);
    if (!res.verified_feasible) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::HardConstraintViolation,
            .context="Independent RCPSP capacity/precedence verifier rejected schedule",
            .diagnostic_value=static_cast<Real>(makespan),
        });
    }
    return res;
}

bool verify_rcpsp_schedule(
    const RcpspProblem& prob,
    std::span<const std::uint32_t> start_times,
    std::span<const std::uint32_t> finish_times) noexcept {
    const std::uint32_t n = prob.network.num_activities;
    const std::uint32_t k_res = prob.num_resources;
    if (n == 0U ||
        (k_res > 0U && static_cast<std::size_t>(n) > (std::numeric_limits<std::size_t>::max() / k_res)) ||
        prob.durations.size() != n || start_times.size() < n ||
        finish_times.size() < n || prob.capacities.size() != k_res ||
        prob.demands.size() != static_cast<std::size_t>(n) * k_res) {
        return false;
    }

    std::uint32_t makespan = 0U;
    for (std::uint32_t i = 0; i < n; ++i) {
        if (finish_times[i] != start_times[i] + prob.durations[i]) {
            return false;
        }
        if (finish_times[i] > makespan) {
            makespan = finish_times[i];
        }
        // Check finish-to-start precedence constraints.
        const std::uint32_t p_begin = prob.network.pred_offsets[i];
        const std::uint32_t p_end = prob.network.pred_offsets[i + 1U];
        for (std::uint32_t e = p_begin; e < p_end; ++e) {
            const std::uint32_t u = prob.network.pred_nodes[e];
            if (start_times[i] < finish_times[u]) {
                return false;
            }
        }
    }

    // Independent period-by-period capacity check: sum_{active(t)} r_{ik} <= R_k.
    for (std::uint32_t t = 0; t < makespan; ++t) {
        for (std::uint32_t k = 0; k < k_res; ++k) {
            std::uint64_t total_req = 0;
            for (std::uint32_t i = 0; i < n; ++i) {
                if (start_times[i] <= t && t < finish_times[i]) {
                    total_req += prob.demands[static_cast<std::size_t>(i) * k_res + k];
                }
            }
            if (total_req > prob.capacities[k]) {
                return false;
            }
        }
    }
    return true;
}

// ============================================================================
// 6. K >= 2 Comparative Schedule Ranking (§2.3, TEST_MAP S5)
// ============================================================================

PlanResult<void> rank_schedule_candidates(
    std::span<const ScheduleCandidateMetrics> candidates,
    Real weight_p80,
    Real weight_p95,
    Real weight_cost,
    std::span<RankedScheduleCandidate> out_ranked) noexcept {
    const auto card_res = validate_comparison_cardinality(candidates.size());
    if (!card_res.has_value()) {
        return std::unexpected(card_res.error());
    }
    if (candidates.size() > static_cast<std::size_t>(std::numeric_limits<std::uint32_t>::max()) ||
        out_ranked.size() < candidates.size()) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="out_ranked buffer smaller than candidate count",
            .diagnostic_value=static_cast<Real>(candidates.size()),
        });
    }
    if (!std::isfinite(weight_p80) || !std::isfinite(weight_p95) || !std::isfinite(weight_cost) ||
        weight_p80 < 0.0 || weight_p95 < 0.0 || weight_cost < 0.0) {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="Ranking weights must be finite and non-negative",
            .diagnostic_value=weight_p80,
        });
    }

    const std::size_t k = candidates.size();
    for (std::size_t i = 0; i < k; ++i) {
        const auto& c = candidates[i];
        if (!std::isfinite(c.p50) || !std::isfinite(c.p80) || !std::isfinite(c.p95) ||
            !std::isfinite(c.mean_makespan) || !std::isfinite(c.total_cost)) {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="ScheduleCandidateMetrics contains non-finite value",
                .diagnostic_value=static_cast<Real>(i),
            });
        }
        out_ranked[i].candidate_id = c.candidate_id;
        out_ranked[i].composite_score =
            weight_p80 * c.p80 + weight_p95 * c.p95 + weight_cost * c.total_cost;
        out_ranked[i].feasible = c.feasible;
        out_ranked[i].rank = 0U;
    }

    // Feasible candidates always precede infeasible candidates; ties broken by ID.
    std::ranges::sort(out_ranked.first(k),
                      [](const RankedScheduleCandidate& a, const RankedScheduleCandidate& b) noexcept {
                          if (a.feasible != b.feasible) {
                              return a.feasible;
                          }
                          if (a.composite_score != b.composite_score) {
                              return a.composite_score < b.composite_score;
                          }
                          return a.candidate_id < b.candidate_id;
                      });

    for (std::size_t i = 0; i < k; ++i) {
        out_ranked[i].rank = static_cast<std::uint32_t>(i + 1U);
    }
    return {};
}

}  // namespace gravity::plan
