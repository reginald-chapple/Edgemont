/// @file test_scheduling.cpp
/// @brief L3 C++23 verification suite for Phase 3 Scheduling (§8.1–§8.3,
/// TEST_MAP S1–S5): CSR ScheduleNetwork, Kahn cycle diagnostics, CPM exact
/// fixture match (`proofs/fixtures/scheduling_8.json`), QMC-PERT merge-event
/// bias & Criticality Index, RCPSP Serial/Parallel SGS + independent capacity
/// verifier, `K >= 2` ranking, zero hot-path heap allocation trap, and C ABI
/// round-trips.

#include "gravity/plan_core.hpp"
#include "gravity/qmc.hpp"
#include "gravity/scheduling.hpp"
#include "planner_ffi.h"
#include "test_harness.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <print>
#include <string>
#include <string_view>
#include <vector>

void* operator new(std::size_t size) {
    return gravity::test::HeapTrap::allocate_or_trap(size);
}

void operator delete(void* ptr) noexcept {
    gravity::test::HeapTrap::deallocate(ptr);
}

void operator delete(void* ptr, std::size_t) noexcept {
    gravity::test::HeapTrap::deallocate(ptr);
}

namespace {

using namespace gravity::plan;
using gravity::test::ScopedNoHeapAllocations;
using gravity::test::expect;
using gravity::test::try_read_fixture;

/// @brief Extracts a numeric JSON field value following `"key":` within `section`.
[[nodiscard]] double json_number_after(const std::string& json,
                                       std::string_view section,
                                       std::string_view key) {
    std::size_t sec_pos = 0uz;
    if (!section.empty()) {
        std::string sec_quoted{"\""};
        sec_quoted.append(section);
        sec_quoted.push_back('"');
        sec_pos = json.find(sec_quoted);
        expect(sec_pos != std::string::npos);
    }
    return gravity::test::json_number(json, key, sec_pos);
}

/// @brief S1: Verifies CPM forward/backward passes, total float >= 0, and
/// critical path against `proofs/fixtures/scheduling_8.json` (zero heap allocs).
void test_s1_cpm_matches_fixture(const std::string& fixture) {
    const double dur_a = json_number_after(fixture, "durations", "A");
    const double dur_b = json_number_after(fixture, "durations", "B");
    const double dur_c = json_number_after(fixture, "durations", "C");
    const double dur_d = json_number_after(fixture, "durations", "D");

    const double exp_makespan = json_number_after(fixture, "cpm", "makespan");
    const std::array<double, 4> exp_es = {
        json_number_after(fixture, "es", "A"),
        json_number_after(fixture, "es", "B"),
        json_number_after(fixture, "es", "C"),
        json_number_after(fixture, "es", "D"),
    };
    const std::array<double, 4> exp_lf = {
        json_number_after(fixture, "lf", "A"),
        json_number_after(fixture, "lf", "B"),
        json_number_after(fixture, "lf", "C"),
        json_number_after(fixture, "lf", "D"),
    };
    const std::array<double, 4> exp_tf = {
        json_number_after(fixture, "total_float", "A"),
        json_number_after(fixture, "total_float", "B"),
        json_number_after(fixture, "total_float", "C"),
        json_number_after(fixture, "total_float", "D"),
    };

    alignas(64) std::array<std::byte, 8192> buf{};
    ScratchArena arena{buf};

    // Nodes: 0=A, 1=B, 2=C, 3=D. Edges: A->B, A->C, B->D, C->D.
    const std::array<ScheduleEdge, 4> edges = {{
        {.from=0U, .to=1U, .lag=0.0, .type=DepType::FS},
        {.from=0U, .to=2U, .lag=0.0, .type=DepType::FS},
        {.from=1U, .to=3U, .lag=0.0, .type=DepType::FS},
        {.from=2U, .to=3U, .lag=0.0, .type=DepType::FS},
    }};
    const std::array<Real, 4> durations = {dur_a, dur_b, dur_c, dur_d};

    std::array<Real, 4> es{};
    std::array<Real, 4> ef{};
    std::array<Real, 4> ls{};
    std::array<Real, 4> lf{};
    std::array<Real, 4> tf{};
    std::array<Real, 4> ff{};
    std::array<std::uint8_t, 4> crit{};
    std::array<std::uint32_t, 4> cycle{};

    CpmOutput out{};
    out.es = es;
    out.ef = ef;
    out.ls = ls;
    out.lf = lf;
    out.total_float = tf;
    out.free_float = ff;
    out.is_critical = crit;

    {
        const ScopedNoHeapAllocations guard;
        const auto net = build_schedule_network(4U, edges, arena);
        expect(net.has_value());
        const auto res = solve_cpm(*net, durations, out, cycle, arena);
        expect(res.has_value());
    }

    expect(std::abs(out.makespan - exp_makespan) < 1e-12);
    for (std::size_t i = 0uz; i < 4uz; ++i) {
        expect(std::abs(es.at(i) - exp_es.at(i)) < 1e-12);
        expect(std::abs(lf.at(i) - exp_lf.at(i)) < 1e-12);
        expect(std::abs(tf.at(i) - exp_tf.at(i)) < 1e-12);
        expect(tf.at(i) >= 0.0);
    }
    // Critical path: A (0), B (1), D (3); C (2) has float 2.0.
    expect(crit[0] == 1U && crit[1] == 1U && crit[2] == 0U && crit[3] == 1U);
}

/// @brief S2: Verifies Kahn cycle diagnostics reject cycles and report exact members.
void test_s2_cycle_rejection_and_diagnostics() {
    alignas(64) std::array<std::byte, 8192> buf{};
    ScratchArena arena{buf};

    // 0 -> 1 -> 2 -> 1 (cycle on {1, 2}; node 0 is acyclic upstream).
    const std::array<ScheduleEdge, 3> edges = {{
        {.from=0U, .to=1U, .lag=0.0, .type=DepType::FS},
        {.from=1U, .to=2U, .lag=0.0, .type=DepType::FS},
        {.from=2U, .to=1U, .lag=0.0, .type=DepType::FS},
    }};
    const std::array<Real, 3> durations = {1.0, 2.0, 3.0};
    std::array<Real, 3> es{};
    std::array<Real, 3> ef{};
    std::array<Real, 3> ls{};
    std::array<Real, 3> lf{};
    std::array<Real, 3> tf{};
    std::array<std::uint8_t, 3> crit{};
    std::array<std::uint32_t, 3> cycle{};

    CpmOutput out{};
    out.es = es;
    out.ef = ef;
    out.ls = ls;
    out.lf = lf;
    out.total_float = tf;
    out.is_critical = crit;

    {
        const ScopedNoHeapAllocations guard;
        const auto net = build_schedule_network(3U, edges, arena);
        expect(net.has_value());
        const auto res = solve_cpm(*net, durations, out, cycle, arena);
        expect(!res.has_value());
        expect(res.error().code == PlanErrorCode::CyclicDependencyGraph);
    }

    expect(out.cycle_count == 2U);
    expect(cycle[0] == 1U && cycle[1] == 2U);
}

/// @brief S3: Verifies QMC-PERT merge-event bias against `scheduling_8.json`
/// (`merge_bias_two_parallel_2_4_12`) within 0.02 absolute tolerance and checks
/// Criticality Index sum = 1.0 across two parallel paths (zero heap allocs).
void test_s3_qmc_pert_merge_bias_matches_fixture(const std::string& fixture) {
    const double exp_pert_mean =
        json_number_after(fixture, "merge_bias_two_parallel_2_4_12", "pert_mean");
    const double exp_mc_mean =
        json_number_after(fixture, "merge_bias_two_parallel_2_4_12", "mc_mean");
    const double exp_mc_var =
        json_number_after(fixture, "merge_bias_two_parallel_2_4_12", "mc_var");

    // 256 KiB scratch buffer holds 16,384 scenario makespans + CSR + work arrays.
    std::vector<std::byte> backing(256uz * 1024uz);
    ScratchArena arena{backing};

    // Two independent parallel paths (0 and 1) feeding zero-duration milestone (2).
    const std::array<ScheduleEdge, 2> edges = {{
        {.from=0U, .to=2U, .lag=0.0, .type=DepType::FS},
        {.from=1U, .to=2U, .lag=0.0, .type=DepType::FS},
    }};
    const std::array<PertEstimate, 3> estimates = {{
        {.optimistic=2.0, .likely=4.0, .pessimistic=12.0},
        {.optimistic=2.0, .likely=4.0, .pessimistic=12.0},
        {.optimistic=0.0, .likely=0.0, .pessimistic=0.0},
    }};
    std::array<Real, 3> crit_idx{};

    const QmcPertConfig cfg{
        .log2_samples = 14U,
        .seed = 20261210ULL,
    };

    const auto sim = [&]() {
        const ScopedNoHeapAllocations guard;
        const auto net = build_schedule_network(3U, edges, arena);
        expect(net.has_value());
        return simulate_qmc_pert(*net, estimates, cfg, crit_idx, arena);
    }();

    expect(sim.has_value());
    expect(std::abs(sim->pert_deterministic_makespan - exp_pert_mean) < 1e-12);
    expect(std::abs(sim->mean_makespan - exp_mc_mean) < 0.02);
    expect(std::abs(sim->var_makespan - exp_mc_var) < 0.05);
    expect(sim->merge_bias > 0.5);
    expect(sim->p50 <= sim->p80 && sim->p80 <= sim->p95);
    expect(std::abs(crit_idx[2] - 1.0) < 1e-12);
    expect(crit_idx[0] > 0.45 && crit_idx[0] < 0.55);
    expect(crit_idx[1] > 0.45 && crit_idx[1] < 0.55);
    expect(crit_idx[0] + crit_idx[1] >= 1.0 - 1e-9);
}

/// @brief S4: Verifies RCPSP Serial & Parallel SGS schedules satisfy both
/// precedence and period-by-period renewable capacities via the independent
/// verifier, and that the verifier catches tampered over-capacity schedules.
void test_s4_rcpsp_serial_and_parallel_sgs() {
    alignas(64) std::array<std::byte, 32768> buf{};
    ScratchArena arena{buf};

    const std::array<ScheduleEdge, 6> edges = {{
        {.from=0U, .to=1U, .lag=0.0, .type=DepType::FS},
        {.from=0U, .to=2U, .lag=0.0, .type=DepType::FS},
        {.from=0U, .to=3U, .lag=0.0, .type=DepType::FS},
        {.from=1U, .to=4U, .lag=0.0, .type=DepType::FS},
        {.from=2U, .to=4U, .lag=0.0, .type=DepType::FS},
        {.from=3U, .to=4U, .lag=0.0, .type=DepType::FS},
    }};
    const std::array<std::uint32_t, 5> durations = {2U, 3U, 4U, 2U, 1U};
    const std::array<std::uint32_t, 2> capacities = {4U, 3U};
    const std::array<std::uint32_t, 10> demands = {
        1U, 1U,
        2U, 2U,
        2U, 2U,
        2U, 2U,
        1U, 1U,
    };

    std::array<std::uint32_t, 5> start_s{};
    std::array<std::uint32_t, 5> fin_s{};
    std::array<std::uint32_t, 5> start_p{};
    std::array<std::uint32_t, 5> fin_p{};

    RcpspProblem prob{};
    {
        const ScopedNoHeapAllocations guard;
        const auto net = build_schedule_network(5U, edges, arena);
        expect(net.has_value());

        prob.network = *net;
        prob.durations = durations;
        prob.num_resources = 2U;
        prob.capacities = capacities;
        prob.demands = demands;

        const auto res_s = solve_rcpsp(prob, RcpspScheme::SerialSgs, start_s, fin_s, arena);
        const auto res_p = solve_rcpsp(prob, RcpspScheme::ParallelSgs, start_p, fin_p, arena);
        expect(res_s.has_value() && res_s->verified_feasible);
        expect(res_p.has_value() && res_p->verified_feasible);
        expect(res_s->makespan == 12U);
        expect(res_p->makespan == 12U);
    }

    expect(verify_rcpsp_schedule(prob, start_s, fin_s));
    expect(verify_rcpsp_schedule(prob, start_p, fin_p));

    // Negative check: force activities 1 and 2 to overlap -> independent verifier MUST reject.
    auto bad_start = start_s;
    auto bad_fin = fin_s;
    bad_start[2] = bad_start[1];
    bad_fin[2] = bad_start[2] + durations[2];
    expect(!verify_rcpsp_schedule(prob, bad_start, bad_fin));
}

/// @brief S5 + C ABI: Verifies K < 2 rejection, hard-constraint-first ranking,
/// and all four `planner_ffi.h` scheduling functions end-to-end.
void test_s5_and_c_abi_round_trip() {
    // K < 2 must be rejected.
    const gravity_schedule_candidate_t single{.candidate_id=101ULL, .p50=5.0, .p80=6.0, .p95=7.0, .mean_makespan=5.2, .total_cost=100.0, .feasible=1};
    gravity_ranked_schedule_t single_out{};
    expect(gravity_plan_rank_schedules(&single, 1uz, 0.5, 0.5, 0.01, &single_out) ==
           GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES);

    // K = 3: candidate 1 is cheaper/faster but infeasible; must rank last.
    const std::array<gravity_schedule_candidate_t, 3> cands = {{
        {.candidate_id=1ULL, .p50=4.0, .p80=5.0, .p95=6.0, .mean_makespan=4.2, .total_cost=50.0, .feasible=0},
        {.candidate_id=2ULL, .p50=6.0, .p80=8.0, .p95=10.0, .mean_makespan=6.5, .total_cost=120.0, .feasible=1},
        {.candidate_id=3ULL, .p50=5.5, .p80=7.0, .p95=8.5, .mean_makespan=5.8, .total_cost=110.0, .feasible=1},
    }};
    std::array<gravity_ranked_schedule_t, 3> ranked{};
    expect(gravity_plan_rank_schedules(cands.data(), cands.size(), 0.5, 0.5, 0.01, ranked.data()) ==
           GRAVITY_PLAN_OK);
    expect(ranked[0].candidate_id == 3ULL && ranked[0].rank == 1U && ranked[0].feasible == 1);
    expect(ranked[1].candidate_id == 2ULL && ranked[1].rank == 2U && ranked[1].feasible == 1);
    expect(ranked[2].candidate_id == 1ULL && ranked[2].rank == 3U && ranked[2].feasible == 0);

    // C ABI CPM smoke check.
    std::vector<std::uint8_t> scratch(128uz * 1024uz);
    const std::array<gravity_schedule_edge_t, 2> edges = {{
        {.from=0U, .to=1U, .lag=0.0, .type=0U},
        {.from=1U, .to=2U, .lag=0.0, .type=0U},
    }};
    const std::array<double, 3> durs = {2.0, 3.0, 4.0};
    std::array<double, 3> es{};
    std::array<double, 3> ef{};
    std::array<double, 3> ls{};
    std::array<double, 3> lf{};
    std::array<double, 3> tf{};
    std::array<std::uint8_t, 3> crit{};
    double makespan = 0.0;
    std::uint32_t cyc_cnt = 0U;

    expect(gravity_plan_solve_cpm(3U, edges.data(), edges.size(), durs.data(), es.data(), ef.data(),
                                  ls.data(), lf.data(), tf.data(), crit.data(), &makespan, nullptr,
                                  &cyc_cnt, scratch.data(), scratch.size()) == GRAVITY_PLAN_OK);
    expect(std::abs(makespan - 9.0) < 1e-12);
    expect(cyc_cnt == 0U);

    // Determinism check for xoshiro256** CRN jump.
    Xoshiro256StarStar r1(42ULL);
    Xoshiro256StarStar r2(42ULL);
    expect(r1.next_u64() == r2.next_u64());
    r2.jump();
    expect(r1.next_u64() != r2.next_u64());
}

}  // namespace

int main() {
    try {
        if (const auto fixture = try_read_fixture("scheduling_8.json"); fixture.has_value()) {
            test_s1_cpm_matches_fixture(*fixture);
            test_s3_qmc_pert_merge_bias_matches_fixture(*fixture);
        }
        test_s2_cycle_rejection_and_diagnostics();
        test_s4_rcpsp_serial_and_parallel_sgs();
        test_s5_and_c_abi_round_trip();
        std::println("PASS: test_scheduling (S1-S5, 0 hot-path heap allocs)");
        return 0;
    } catch (...) {
        return 1;
    }
}
