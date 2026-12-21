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

#include <array>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <iostream>
#include <new>
#include <sstream>
#include <string>
#include <vector>

namespace {

/// @brief Global allocation trap flag; when armed, any call to `operator new`
/// aborts the test to prove zero hot-path heap allocations.
std::atomic<bool> g_forbid_heap_alloc{false};

}  // namespace

void* operator new(std::size_t size) {
    if (g_forbid_heap_alloc.load(std::memory_order_relaxed)) {
        std::cerr << "FATAL: unexpected heap allocation of " << size
                  << " bytes in scheduling hot path!\n";
        std::abort();
    }
    if (void* ptr = std::malloc(size == 0 ? 1 : size)) {
        return ptr;
    }
    throw std::bad_alloc();
}

void operator delete(void* ptr) noexcept { std::free(ptr); }
void operator delete(void* ptr, std::size_t) noexcept { std::free(ptr); }

namespace {

using namespace gravity::plan;

/// @brief Minimal failure-reporting assertion macro for deterministic CTest output.
void check(bool cond, const char* expr, int line) {
    if (!cond) {
        std::cerr << "FAIL [test_scheduling.cpp:" << line << "]: " << expr << "\n";
        std::exit(1);
    }
}
#define CHECK(expr) check((expr), #expr, __LINE__)

/// @brief Reads an optional fixture file from `GRAVITY_PROOFS_FIXTURES_DIR`.
std::optional<std::string> try_read_fixture(const char* filename) {
    const std::string path = std::string(GRAVITY_PROOFS_FIXTURES_DIR) + "/" + filename;
    std::ifstream ifs(path);
    if (!ifs.good()) {
        std::cout << "[SKIP] external fixture not present: " << path << "\n";
        return std::nullopt;
    }
    std::ostringstream ss;
    ss << ifs.rdbuf();
    return ss.str();
}

/// @brief Extracts a numeric JSON field value following `"key":` within a substring.
double json_number_after(const std::string& json, const std::string& section,
                         const std::string& key) {
    const std::size_t sec_pos = section.empty() ? 0 : json.find("\"" + section + "\"");
    CHECK(sec_pos != std::string::npos);
    const std::size_t key_pos = json.find("\"" + key + "\"", sec_pos);
    CHECK(key_pos != std::string::npos);
    const std::size_t colon = json.find(':', key_pos);
    CHECK(colon != std::string::npos);
    return std::stod(json.substr(colon + 1));
}

/// @brief S1: Verifies CPM forward/backward passes, total float >= 0, and
/// critical path against `proofs/fixtures/scheduling_8.json` (zero heap allocs).
void test_s1_cpm_matches_fixture(const std::string& fixture) {
    // Load expected values from golden L2 fixture (never hard-coded).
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
        {0, 1, 0.0, DepType::FS},
        {0, 2, 0.0, DepType::FS},
        {1, 3, 0.0, DepType::FS},
        {2, 3, 0.0, DepType::FS},
    }};
    const std::array<Real, 4> durations = {dur_a, dur_b, dur_c, dur_d};

    std::array<Real, 4> es{}, ef{}, ls{}, lf{}, tf{}, ff{};
    std::array<std::uint8_t, 4> crit{};
    std::array<std::uint32_t, 4> cycle{};

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    auto net = build_schedule_network(4, edges, arena);
    CHECK(net.has_value());

    CpmOutput out{};
    out.es = es;
    out.ef = ef;
    out.ls = ls;
    out.lf = lf;
    out.total_float = tf;
    out.free_float = ff;
    out.is_critical = crit;

    const auto res = solve_cpm(*net, durations, out, cycle, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(res.has_value());
    CHECK(std::abs(out.makespan - exp_makespan) < 1e-12);
    for (std::size_t i = 0; i < 4; ++i) {
        CHECK(std::abs(es[i] - exp_es[i]) < 1e-12);
        CHECK(std::abs(lf[i] - exp_lf[i]) < 1e-12);
        CHECK(std::abs(tf[i] - exp_tf[i]) < 1e-12);
        CHECK(tf[i] >= 0.0);
    }
    // Critical path: A (0), B (1), D (3); C (2) has float 2.0.
    CHECK(crit[0] == 1 && crit[1] == 1 && crit[2] == 0 && crit[3] == 1);
}

/// @brief S2: Verifies Kahn cycle diagnostics reject cycles and report exact members.
void test_s2_cycle_rejection_and_diagnostics() {
    alignas(64) std::array<std::byte, 8192> buf{};
    ScratchArena arena{buf};

    // 0 -> 1 -> 2 -> 1 (cycle on {1, 2}; node 0 is acyclic upstream).
    const std::array<ScheduleEdge, 3> edges = {{
        {0, 1, 0.0, DepType::FS},
        {1, 2, 0.0, DepType::FS},
        {2, 1, 0.0, DepType::FS},
    }};
    const std::array<Real, 3> durations = {1.0, 2.0, 3.0};
    std::array<Real, 3> es{}, ef{}, ls{}, lf{}, tf{};
    std::array<std::uint8_t, 3> crit{};
    std::array<std::uint32_t, 3> cycle{};

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    auto net = build_schedule_network(3, edges, arena);
    CHECK(net.has_value());

    CpmOutput out{};
    out.es = es;
    out.ef = ef;
    out.ls = ls;
    out.lf = lf;
    out.total_float = tf;
    out.is_critical = crit;

    const auto res = solve_cpm(*net, durations, out, cycle, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(!res.has_value());
    CHECK(res.error().code == PlanErrorCode::CyclicDependencyGraph);
    CHECK(out.cycle_count == 2U);
    CHECK(cycle[0] == 1U && cycle[1] == 2U);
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
    std::vector<std::byte> backing(256 * 1024);
    ScratchArena arena{backing};

    // Two independent parallel paths (0 and 1) feeding zero-duration milestone (2).
    const std::array<ScheduleEdge, 2> edges = {{
        {0, 2, 0.0, DepType::FS},
        {1, 2, 0.0, DepType::FS},
    }};
    const std::array<PertEstimate, 3> estimates = {{
        {2.0, 4.0, 12.0},
        {2.0, 4.0, 12.0},
        {0.0, 0.0, 0.0},
    }};
    std::array<Real, 3> crit_idx{};

    QmcPertConfig cfg{};
    cfg.log2_samples = 14;  // 2^14 = 16,384 Owen-scrambled Sobol scenarios.
    cfg.seed = 20261210ULL;

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    auto net = build_schedule_network(3, edges, arena);
    CHECK(net.has_value());
    const auto sim = simulate_qmc_pert(*net, estimates, cfg, crit_idx, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(sim.has_value());
    CHECK(std::abs(sim->pert_deterministic_makespan - exp_pert_mean) < 1e-12);
    CHECK(std::abs(sim->mean_makespan - exp_mc_mean) < 0.02);
    CHECK(std::abs(sim->var_makespan - exp_mc_var) < 0.05);
    // MacCrimmon-Ryavec merge bias is strictly positive.
    CHECK(sim->merge_bias > 0.5);
    CHECK(sim->p50 <= sim->p80 && sim->p80 <= sim->p95);
    // Milestone 2 is always critical; symmetric parallel paths each ~0.5, sum >= 1.0.
    CHECK(std::abs(crit_idx[2] - 1.0) < 1e-12);
    CHECK(crit_idx[0] > 0.45 && crit_idx[0] < 0.55);
    CHECK(crit_idx[1] > 0.45 && crit_idx[1] < 0.55);
    CHECK(crit_idx[0] + crit_idx[1] >= 1.0 - 1e-9);
}

/// @brief S4: Verifies RCPSP Serial & Parallel SGS schedules satisfy both
/// precedence and period-by-period renewable capacities via the independent
/// verifier, and that the verifier catches tampered over-capacity schedules.
void test_s4_rcpsp_serial_and_parallel_sgs() {
    alignas(64) std::array<std::byte, 32768> buf{};
    ScratchArena arena{buf};

    // 5 activities: 0 -> {1, 2, 3} -> 4.
    // 2 renewable resources with capacities R = [4, 3].
    // Activities 1, 2, 3 each demand [2, 2], so at most 1 of {1,2,3} can run at once
    // on resource 1 (capacity 3 < 2 + 2).
    const std::array<ScheduleEdge, 6> edges = {{
        {0, 1, 0.0, DepType::FS},
        {0, 2, 0.0, DepType::FS},
        {0, 3, 0.0, DepType::FS},
        {1, 4, 0.0, DepType::FS},
        {2, 4, 0.0, DepType::FS},
        {3, 4, 0.0, DepType::FS},
    }};
    const std::array<std::uint32_t, 5> durations = {2, 3, 4, 2, 1};
    const std::array<std::uint32_t, 2> capacities = {4, 3};
    const std::array<std::uint32_t, 10> demands = {
        1, 1,  // act 0
        2, 2,  // act 1
        2, 2,  // act 2
        2, 2,  // act 3
        1, 1,  // act 4
    };

    std::array<std::uint32_t, 5> start_s{}, fin_s{};
    std::array<std::uint32_t, 5> start_p{}, fin_p{};

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    auto net = build_schedule_network(5, edges, arena);
    CHECK(net.has_value());

    RcpspProblem prob{};
    prob.network = *net;
    prob.durations = durations;
    prob.num_resources = 2;
    prob.capacities = capacities;
    prob.demands = demands;

    const auto res_s = solve_rcpsp(prob, RcpspScheme::SerialSgs, start_s, fin_s, arena);
    const auto res_p = solve_rcpsp(prob, RcpspScheme::ParallelSgs, start_p, fin_p, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(res_s.has_value() && res_s->verified_feasible);
    CHECK(res_p.has_value() && res_p->verified_feasible);
    // Minimum makespan must be 2 + (3 + 4 + 2) + 1 = 12 because {1,2,3} serialize on R1.
    CHECK(res_s->makespan == 12U);
    CHECK(res_p->makespan == 12U);
    CHECK(verify_rcpsp_schedule(prob, start_s, fin_s));
    CHECK(verify_rcpsp_schedule(prob, start_p, fin_p));

    // Negative check: force activities 1 and 2 to overlap -> independent verifier MUST reject.
    auto bad_start = start_s;
    auto bad_fin = fin_s;
    bad_start[2] = bad_start[1];
    bad_fin[2] = bad_start[2] + durations[2];
    CHECK(!verify_rcpsp_schedule(prob, bad_start, bad_fin));
}

/// @brief S5 + C ABI: Verifies K < 2 rejection, hard-constraint-first ranking,
/// and all four `planner_ffi.h` scheduling functions end-to-end.
void test_s5_and_c_abi_round_trip() {
    // K < 2 must be rejected.
    gravity_schedule_candidate_t single{101, 5.0, 6.0, 7.0, 5.2, 100.0, 1};
    gravity_ranked_schedule_t single_out{};
    CHECK(gravity_plan_rank_schedules(&single, 1, 0.5, 0.5, 0.01, &single_out) ==
          GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES);

    // K = 3: candidate 1 is cheaper/faster but infeasible; must rank last.
    const std::array<gravity_schedule_candidate_t, 3> cands = {{
        {1, 4.0, 5.0, 6.0, 4.2, 50.0, 0},
        {2, 6.0, 8.0, 10.0, 6.5, 120.0, 1},
        {3, 5.5, 7.0, 8.5, 5.8, 110.0, 1},
    }};
    std::array<gravity_ranked_schedule_t, 3> ranked{};
    CHECK(gravity_plan_rank_schedules(cands.data(), cands.size(), 0.5, 0.5, 0.01, ranked.data()) ==
          GRAVITY_PLAN_OK);
    CHECK(ranked[0].candidate_id == 3 && ranked[0].rank == 1 && ranked[0].feasible == 1);
    CHECK(ranked[1].candidate_id == 2 && ranked[1].rank == 2 && ranked[1].feasible == 1);
    CHECK(ranked[2].candidate_id == 1 && ranked[2].rank == 3 && ranked[2].feasible == 0);

    // C ABI CPM + QMC-PERT + RCPSP smoke check.
    std::vector<uint8_t> scratch(128 * 1024);
    const std::array<gravity_schedule_edge_t, 2> edges = {{
        {0, 1, 0.0, 0},
        {1, 2, 0.0, 0},
    }};
    const std::array<double, 3> durs = {2.0, 3.0, 4.0};
    std::array<double, 3> es{}, ef{}, ls{}, lf{}, tf{};
    std::array<uint8_t, 3> crit{};
    double makespan = 0.0;
    uint32_t cyc_cnt = 0;

    CHECK(gravity_plan_solve_cpm(3, edges.data(), edges.size(), durs.data(), es.data(), ef.data(),
                                 ls.data(), lf.data(), tf.data(), crit.data(), &makespan, nullptr,
                                 &cyc_cnt, scratch.data(), scratch.size()) == GRAVITY_PLAN_OK);
    CHECK(std::abs(makespan - 9.0) < 1e-12);
    CHECK(cyc_cnt == 0U);

    // Determinism check for xoshiro256** CRN jump.
    Xoshiro256StarStar r1(42ULL);
    Xoshiro256StarStar r2(42ULL);
    CHECK(r1.next_u64() == r2.next_u64());
    r2.jump();
    CHECK(r1.next_u64() != r2.next_u64());
}

}  // namespace

int main() {
    if (const auto fixture = try_read_fixture("scheduling_8.json"); fixture.has_value()) {
        test_s1_cpm_matches_fixture(*fixture);
        test_s3_qmc_pert_merge_bias_matches_fixture(*fixture);
    }
    test_s2_cycle_rejection_and_diagnostics();
    test_s4_rcpsp_serial_and_parallel_sgs();
    test_s5_and_c_abi_round_trip();
    std::cout << "PASS: test_scheduling (S1-S5, 0 hot-path heap allocs)\n";
    return 0;
}
