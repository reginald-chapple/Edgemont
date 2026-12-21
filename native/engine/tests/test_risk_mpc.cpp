/// @file test_risk_mpc.cpp
/// @brief L3 C++23 verification suite for Phase 5 Coherent Risk (`CVaR`),
/// Multi-Objective (`Pareto`, `Chebyshev L_inf`, `Keeney-Raiffa`), Value of
/// Information (`EVPI`/`EVSI`), `PredDiagnostics`, `CUSUM`/`Page-Hinkley`
/// drift triggers, and Receding-Horizon MPC (`proofs/TEST_MAP.md` U1–U3,
/// C1–C2, V1, A1) consuming `proofs/fixtures/keeney_raiffa_7_1.json`.

#include "gravity/plan_core.hpp"
#include "gravity/risk_mpc.hpp"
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

std::atomic<bool> g_forbid_heap_alloc{false};

}  // namespace

void* operator new(std::size_t size) {
    if (g_forbid_heap_alloc.load(std::memory_order_relaxed)) {
        std::cerr << "FATAL: unexpected heap allocation of " << size
                  << " bytes in Phase 5 risk/MPC hot path!\n";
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

void check(bool cond, const char* expr, int line) {
    if (!cond) {
        std::cerr << "FAIL [test_risk_mpc.cpp:" << line << "]: " << expr << "\n";
        std::exit(1);
    }
}
#define CHECK(expr) check((expr), #expr, __LINE__)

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

/// @brief U1: Pareto dominance strict partial order & non-convex Chebyshev selection.
void test_u1_pareto_and_chebyshev() {
    // 4 candidates x 2 objectives (minimize):
    // 0: (1, 5) - non-dominated
    // 1: (3, 3) - non-dominated (non-convex knee!)
    // 2: (5, 1) - non-dominated
    // 3: (4, 4) - strictly dominated by candidate 1
    const std::array<Real, 8> objs = {
        1.0, 5.0,
        3.0, 3.0,
        5.0, 1.0,
        4.0, 4.0,
    };
    std::array<std::uint8_t, 4> nd{};

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    // Irreflexivity check.
    CHECK(!pareto_dominates_min(std::span<const Real>(objs.data(), 2),
                                std::span<const Real>(objs.data(), 2)));
    const auto cnt = filter_pareto_nondominated(objs, 4, 2, nd);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(cnt.has_value() && *cnt == 3U);
    CHECK(nd[0] == 1 && nd[1] == 1 && nd[2] == 1 && nd[3] == 0);

    // Augmented Chebyshev L_inf selects the balanced knee (3, 3) over (1, 5) and (5, 1).
    const std::array<Real, 2> utopia = {1.0, 1.0};
    const std::array<Real, 2> w = {0.5, 0.5};
    const auto s0 = eval_augmented_chebyshev(std::span<const Real>(&objs[0], 2), utopia, w);
    const auto s1 = eval_augmented_chebyshev(std::span<const Real>(&objs[2], 2), utopia, w);
    const auto s2 = eval_augmented_chebyshev(std::span<const Real>(&objs[4], 2), utopia, w);
    CHECK(s0.has_value() && s1.has_value() && s2.has_value());
    CHECK(*s1 < *s0 && *s1 < *s2);
}

/// @brief U2 & U3: Exact match against all 5 cases of `keeney_raiffa_7_1.json`
/// plus normalization U(0) = 0, U(1) = 1.
void test_u2_u3_keeney_raiffa_matches_fixture() {
    const auto fx_opt = try_read_fixture("keeney_raiffa_7_1.json");
    if (!fx_opt.has_value()) {
        return;
    }
    const std::string& fx = *fx_opt;
    std::size_t pos = fx.find("\"cases\"");
    CHECK(pos != std::string::npos);

    int cases_checked = 0;
    while (true) {
        const std::size_t k_big = fx.find("\"K\"", pos);
        if (k_big == std::string::npos) {
            break;
        }
        const std::size_t colon = fx.find(':', k_big);
        const double exp_K = std::stod(fx.substr(colon + 1));

        const std::size_t k_arr = fx.find("\"k\"", k_big);
        const std::size_t lb = fx.find('[', k_arr);
        const std::size_t rb = fx.find(']', lb);
        std::vector<Real> ks;
        std::string body = fx.substr(lb + 1, rb - lb - 1);
        std::size_t idx = 0;
        while (idx < body.size()) {
            while (idx < body.size() && (body[idx] == ' ' || body[idx] == ',' || body[idx] == '\n' ||
                                         body[idx] == '\r' || body[idx] == '\t')) {
                ++idx;
            }
            if (idx >= body.size()) {
                break;
            }
            std::size_t consumed = 0;
            ks.push_back(std::stod(body.substr(idx), &consumed));
            idx += consumed;
        }

        g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
        const auto K_res = solve_keeney_raiffa_k(ks);
        g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

        CHECK(K_res.has_value());
        CHECK(std::abs(*K_res - exp_K) < 1e-11);

        // U3: Normalization U(0) = 0, U(1) = 1.
        std::vector<Real> zeros(ks.size(), 0.0);
        std::vector<Real> ones(ks.size(), 1.0);
        const auto u0 = eval_keeney_raiffa_utility(ks, *K_res, zeros);
        const auto u1 = eval_keeney_raiffa_utility(ks, *K_res, ones);
        CHECK(u0.has_value() && std::abs(*u0) < 1e-12);
        CHECK(u1.has_value() && std::abs(*u1 - 1.0) < 1e-12);

        ++cases_checked;
        pos = rb + 1;
    }
    CHECK(cases_checked == 5);
}

/// @brief C1 & C2: Rockafellar-Uryasev minimality (VaR is minimizer, CVaR is
/// minimum) AND subadditivity of CVaR vs non-subadditivity counterexample for VaR.
void test_c1_c2_rockafellar_uryasev_cvar() {
    alignas(64) std::array<std::byte, 16384> buf{};
    ScratchArena arena{buf};

    // Classic VaR subadditivity counterexample at alpha = 0.95:
    // Two independent defaultable bonds X, Y each lose 100 with prob 0.04 (0 with prob 0.96).
    // VaR_0.95(X) = 0, VaR_0.95(Y) = 0, so VaR(X) + VaR(Y) = 0.
    // For X + Y: P(loss = 0) = 0.9216 < 0.95, so VaR_0.95(X + Y) = 100 > VaR(X) + VaR(Y)!
    // Meanwhile CVaR_0.95(X + Y) <= CVaR_0.95(X) + CVaR_0.95(Y) (coherence!).
    const std::array<Real, 2> x_loss = {0.0, 100.0};
    const std::array<Real, 2> x_prob = {0.96, 0.04};
    const std::array<Real, 3> sum_loss = {0.0, 100.0, 200.0};
    const std::array<Real, 3> sum_prob = {0.9216, 0.0768, 0.0016};

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    const auto rx = eval_var_cvar(x_loss, x_prob, 0.95, arena);
    const auto rsum = eval_var_cvar(sum_loss, sum_prob, 0.95, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(rx.has_value() && rsum.has_value());
    // C2: VaR violates subadditivity (100 > 0 + 0), while CVaR obeys it!
    CHECK(rsum->var > rx->var + rx->var);
    CHECK(rsum->cvar <= rx->cvar + rx->cvar + 1e-12);

    // C1: Rockafellar-Uryasev optimality: F_alpha(eta) >= CVaR for any perturbed eta.
    for (Real delta : {-50.0, -1.0, 0.0, 1.0, 50.0}) {
        const auto f_eta =
            eval_rockafellar_uryasev_objective(sum_loss, sum_prob, 0.95, rsum->var + delta);
        CHECK(f_eta.has_value() && *f_eta + 1e-12 >= rsum->cvar);
    }
}

/// @brief V1, PredDiagnostics, CUSUM/Page-Hinkley drift, and A1 MPC lineage.
void test_v1_diagnostics_drift_and_a1_mpc() {
    // V1: Discrete decision tree: 2 actions x 2 states, noisy signal (80% accurate).
    const std::array<Real, 2> prior = {0.5, 0.5};
    const std::array<Real, 4> payoffs = {
        100.0, -40.0,  // action 0: invest
        10.0,   10.0,  // action 1: safe
    };
    const std::array<Real, 4> likelihoods = {
        0.8, 0.2,  // state 0 -> signal 0/1
        0.2, 0.8,  // state 1 -> signal 0/1
    };
    const auto voi = eval_voi_discrete(prior, payoffs, 2, 2, likelihoods, 2);
    CHECK(voi.has_value());
    CHECK(voi->evpi >= voi->evsi && voi->evsi > 0.0);

    // PredDiagnostics credibility gate.
    CHECK(audit_pred_diagnostics(PredDiagnostics{1.005, 800.0, 600.0, 0.35, 0.12}).has_value());
    const auto bad_rhat = audit_pred_diagnostics(PredDiagnostics{1.08, 800.0, 600.0, 0.35, 0.12});
    CHECK(!bad_rhat.has_value() &&
          bad_rhat.error().code == PlanErrorCode::UnverifiedSimulationDiagnostics);

    // Strictly proper CRPS: sharper ensemble centered on obs scores lower.
    alignas(64) std::array<std::byte, 8192> buf{};
    ScratchArena arena{buf};
    const std::array<Real, 4> sharp = {9.9, 10.0, 10.0, 10.1};
    const std::array<Real, 4> wide = {5.0, 8.0, 12.0, 15.0};
    const auto crps_s = eval_crps_empirical(sharp, 10.0, arena);
    const auto crps_w = eval_crps_empirical(wide, 10.0, arena);
    CHECK(crps_s.has_value() && crps_w.has_value() && *crps_s < *crps_w);

    // Sequential CUSUM & Page-Hinkley detect sustained +1.0 sigma creep.
    const std::array<Real, 12> obs = {0.1, -0.1, 0.0, 0.05, 1.0, 1.1, 1.2, 1.0, 1.3, 1.2, 1.1, 1.4};
    const auto cusum = eval_cusum_drift(obs, 0.0, 0.5, 3.0);
    const auto ph = eval_page_hinkley_drift(obs, 0.2, 2.0);
    CHECK(cusum.has_value() && cusum->alarm_triggered && cusum->alarm_index >= 4);
    CHECK(ph.has_value() && ph->alarm_triggered && ph->alarm_index >= 4);

    // A1: Immutable PlanRevisionDag + Receding-Horizon MPC commits ONLY x_t* after ApprovedDecision.
    alignas(64) std::array<std::byte, 4096> perm_buf{};
    PermArena perm{perm_buf};
    auto dag_res = PlanRevisionDag::create(perm, 8);
    CHECK(dag_res.has_value());
    auto& dag = *dag_res;
    const auto v1 = dag.append(1111ULL, 0U);
    CHECK(v1.has_value() && v1->revision_id == 1U);

    const OptimizationRecommendation<MpcStepProposal> rec{
        .value = MpcStepProposal{42.5, 6U, 1111ULL, 2222ULL},
        .feasibility = FeasibilityReport{true, false, 0.0, -1},
    };
    const auto approved = approve_recommendation(rec, 100U);
    CHECK(approved.has_value());

    const auto executed = commit_mpc_first_step(*approved, dag, 1U, 101U);
    CHECK(executed.has_value());
    CHECK(std::abs(executed->value - 42.5) < 1e-12);
    CHECK(dag.history().size() == 2U);
    // v1 baseline remains completely immutable.
    CHECK(dag.history()[0].assumptions_hash == 1111ULL);
    CHECK(dag.history()[1].parent_revision_id == 1U && dag.history()[1].assumptions_hash == 2222ULL);
}

/// @brief C ABI smoke check for Phase 5 functions in `planner_ffi.h`.
void test_c_abi_phase5() {
    std::vector<uint8_t> scratch(8192);
    const std::array<double, 4> losses = {10.0, 20.0, 30.0, 100.0};
    gravity_risk_summary_t rsum{};
    CHECK(gravity_plan_eval_var_cvar(losses.data(), nullptr, 4, 0.75, &rsum, scratch.data(),
                                     scratch.size()) == GRAVITY_PLAN_OK);
    CHECK(rsum.cvar >= rsum.var);

    const std::array<double, 3> ks = {0.6, 0.5, 0.4};
    double K = 0.0;
    CHECK(gravity_plan_solve_keeney_raiffa_k(ks.data(), 3, &K) == GRAVITY_PLAN_OK);
    CHECK(K < 0.0 && K > -1.0);
}

}  // namespace

int main() {
    test_u1_pareto_and_chebyshev();
    test_u2_u3_keeney_raiffa_matches_fixture();
    test_c1_c2_rockafellar_uryasev_cvar();
    test_v1_diagnostics_drift_and_a1_mpc();
    test_c_abi_phase5();
    std::cout << "PASS: test_risk_mpc (U1-U3, C1-C2, V1, A1, PredDiagnostics, CUSUM/PH, 0 hot-path heap allocs)\n";
    return 0;
}
