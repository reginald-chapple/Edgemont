/// @file test_risk_mpc.cpp
/// @brief L3 C++23 verification suite for Phase 5 Coherent Risk (`CVaR`),
/// Multi-Objective (`Pareto`, `Chebyshev L_inf`, `Keeney-Raiffa`), Value of
/// Information (`EVPI`/`EVSI`), `PredDiagnostics`, `CUSUM`/`Page-Hinkley`
/// drift triggers, and Receding-Horizon MPC (`proofs/TEST_MAP.md` U1–U3,
/// C1–C2, V1, A1) consuming `proofs/fixtures/keeney_raiffa_7_1.json`.

#include "gravity/plan_core.hpp"
#include "gravity/risk_mpc.hpp"
#include "planner_ffi.h"
#include "test_harness.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <print>
#include <span>
#include <string>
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
    const std::span<const Real> objs_view{objs};
    std::array<std::uint8_t, 4> nd{};

    {
        const ScopedNoHeapAllocations guard;
        // Irreflexivity check.
        expect(!pareto_dominates_min(objs_view.first(2uz), objs_view.first(2uz)));
        const auto cnt = filter_pareto_nondominated(objs, 4uz, 2uz, nd);
        expect(cnt.has_value() && *cnt == 3U);
    }
    expect(nd[0] == 1U && nd[1] == 1U && nd[2] == 1U && nd[3] == 0U);

    // Augmented Chebyshev L_inf selects the balanced knee (3, 3) over (1, 5) and (5, 1).
    const std::array<Real, 2> utopia = {1.0, 1.0};
    const std::array<Real, 2> w = {0.5, 0.5};
    const auto s0 = eval_augmented_chebyshev(objs_view.subspan(0uz, 2uz), utopia, w);
    const auto s1 = eval_augmented_chebyshev(objs_view.subspan(2uz, 2uz), utopia, w);
    const auto s2 = eval_augmented_chebyshev(objs_view.subspan(4uz, 2uz), utopia, w);
    expect(s0.has_value() && s1.has_value() && s2.has_value());
    expect(*s1 < *s0 && *s1 < *s2);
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
    expect(pos != std::string::npos);

    int cases_checked = 0;
    while (true) {
        const std::size_t k_big = fx.find("\"K\"", pos);
        if (k_big == std::string::npos) {
            break;
        }
        const std::size_t colon = fx.find(':', k_big);
        expect(colon != std::string::npos);
        const double exp_k = std::stod(fx.substr(colon + 1uz));

        const std::size_t k_arr = fx.find("\"k\"", k_big);
        const std::size_t lb = fx.find('[', k_arr);
        const std::size_t rb = fx.find(']', lb);
        expect(lb != std::string::npos && rb != std::string::npos);
        std::vector<Real> ks;
        const std::string body = fx.substr(lb + 1uz, rb - lb - 1uz);
        std::size_t idx = 0uz;
        while (idx < body.size()) {
            while (idx < body.size() &&
                   (body[idx] == ' ' || body[idx] == ',' || body[idx] == '\n' ||
                    body[idx] == '\r' || body[idx] == '\t')) {
                ++idx;
            }
            if (idx >= body.size()) {
                break;
            }
            std::size_t consumed = 0uz;
            ks.push_back(std::stod(body.substr(idx), &consumed));
            idx += consumed;
        }

        const auto k_res = [&]() {
            const ScopedNoHeapAllocations guard;
            return solve_keeney_raiffa_k(ks);
        }();

        expect(k_res.has_value());
        expect(std::abs(*k_res - exp_k) < 1e-11);

        // U3: Normalization U(0) = 0, U(1) = 1.
        const std::vector<Real> zeros(ks.size(), 0.0);
        const std::vector<Real> ones(ks.size(), 1.0);
        const auto u0 = eval_keeney_raiffa_utility(ks, *k_res, zeros);
        const auto u1 = eval_keeney_raiffa_utility(ks, *k_res, ones);
        expect(u0.has_value() && std::abs(*u0) < 1e-12);
        expect(u1.has_value() && std::abs(*u1 - 1.0) < 1e-12);

        ++cases_checked;
        pos = rb + 1uz;
    }
    expect(cases_checked == 5);
}

/// @brief C1 & C2: Rockafellar-Uryasev minimality (VaR is minimizer, CVaR is
/// minimum) AND subadditivity of CVaR vs non-subadditivity counterexample for VaR.
void test_c1_c2_rockafellar_uryasev_cvar() {
    alignas(64) std::array<std::byte, 16384> buf{};
    ScratchArena arena{buf};

    const std::array<Real, 2> x_loss = {0.0, 100.0};
    const std::array<Real, 2> x_prob = {0.96, 0.04};
    const std::array<Real, 3> sum_loss = {0.0, 100.0, 200.0};
    const std::array<Real, 3> sum_prob = {0.9216, 0.0768, 0.0016};

    const auto [rx, rsum] = [&]() {
        const ScopedNoHeapAllocations guard;
        return std::pair{
            eval_var_cvar(x_loss, x_prob, 0.95, arena),
            eval_var_cvar(sum_loss, sum_prob, 0.95, arena),
        };
    }();

    expect(rx.has_value() && rsum.has_value());
    // C2: VaR violates subadditivity (100 > 0 + 0), while CVaR obeys it!
    expect(rsum->var > rx->var + rx->var);
    expect(rsum->cvar <= rx->cvar + rx->cvar + 1e-12);

    // C1: Rockafellar-Uryasev optimality: F_alpha(eta) >= CVaR for any perturbed eta.
    for (const Real delta : {-50.0, -1.0, 0.0, 1.0, 50.0}) {
        const auto f_eta =
            eval_rockafellar_uryasev_objective(sum_loss, sum_prob, 0.95, rsum->var + delta);
        expect(f_eta.has_value() && *f_eta + 1e-12 >= rsum->cvar);
    }
}

/// @brief V1, PredDiagnostics, CUSUM/Page-Hinkley drift, and A1 MPC lineage.
void test_v1_diagnostics_drift_and_a1_mpc() {
    const std::array<Real, 2> prior = {0.5, 0.5};
    const std::array<Real, 4> payoffs = {
        100.0, -40.0,
        10.0,   10.0,
    };
    const std::array<Real, 4> likelihoods = {
        0.8, 0.2,
        0.2, 0.8,
    };
    const auto voi = eval_voi_discrete(prior, payoffs, 2uz, 2uz, likelihoods, 2uz);
    expect(voi.has_value());
    expect(voi->evpi >= voi->evsi && voi->evsi > 0.0);

    // PredDiagnostics credibility gate.
    expect(audit_pred_diagnostics(PredDiagnostics{.split_rhat=1.005, .bulk_ess=800.0, .tail_ess=600.0, .psis_khat=0.35, .crps=0.12}).has_value());
    const auto bad_rhat = audit_pred_diagnostics(PredDiagnostics{.split_rhat=1.08, .bulk_ess=800.0, .tail_ess=600.0, .psis_khat=0.35, .crps=0.12});
    expect(!bad_rhat.has_value() &&
           bad_rhat.error().code == PlanErrorCode::UnverifiedSimulationDiagnostics);

    // Strictly proper CRPS: sharper ensemble centered on obs scores lower.
    alignas(64) std::array<std::byte, 8192> buf{};
    ScratchArena arena{buf};
    const std::array<Real, 4> sharp = {9.9, 10.0, 10.0, 10.1};
    const std::array<Real, 4> wide = {5.0, 8.0, 12.0, 15.0};
    const auto crps_s = eval_crps_empirical(sharp, 10.0, arena);
    const auto crps_w = eval_crps_empirical(wide, 10.0, arena);
    expect(crps_s.has_value() && crps_w.has_value() && *crps_s < *crps_w);

    // Sequential CUSUM & Page-Hinkley detect sustained +1.0 sigma creep.
    const std::array<Real, 12> obs = {0.1, -0.1, 0.0, 0.05, 1.0, 1.1, 1.2, 1.0, 1.3, 1.2, 1.1, 1.4};
    const auto cusum = eval_cusum_drift(obs, 0.0, 0.5, 3.0);
    const auto ph = eval_page_hinkley_drift(obs, 0.2, 2.0);
    expect(cusum.has_value() && cusum->alarm_triggered && cusum->alarm_index >= 4);
    expect(ph.has_value() && ph->alarm_triggered && ph->alarm_index >= 4);

    // A1: Immutable PlanRevisionDag + Receding-Horizon MPC commits ONLY x_t* after ApprovedDecision.
    alignas(64) std::array<std::byte, 4096> perm_buf{};
    PermArena perm{perm_buf};
    auto dag_res = PlanRevisionDag::create(perm, 8uz);
    expect(dag_res.has_value());
    auto& dag = *dag_res;
    const auto v1 = dag.append(1111ULL, 0U);
    expect(v1.has_value() && v1->revision_id == 1ULL);

    const OptimizationRecommendation<MpcStepProposal> rec{
        .value = MpcStepProposal{.first_step_action=42.5, .horizon_steps=6U, .parent_revision_hash=1111ULL, .proposed_assumptions_hash=2222ULL},
        .feasibility = FeasibilityReport{.is_feasible=true, .non_finite_detected=false, .max_violation=0.0, .failing_index=-1},
    };
    const auto approved = approve_recommendation(rec, 100ULL);
    expect(approved.has_value());

    const auto executed = commit_mpc_first_step(*approved, dag, 1U, 101ULL);
    expect(executed.has_value());
    expect(std::abs(executed->value - 42.5) < 1e-12);
    expect(dag.history().size() == 2uz);
    // v1 baseline remains completely immutable.
    expect(dag.history()[0].assumptions_hash == 1111ULL);
    expect(dag.history()[1].parent_revision_id == 1ULL &&
           dag.history()[1].assumptions_hash == 2222ULL);
}

/// @brief C ABI smoke check for Phase 5 functions in `planner_ffi.h`.
void test_c_abi_phase5() {
    std::vector<std::uint8_t> scratch(8192uz);
    const std::array<double, 4> losses = {10.0, 20.0, 30.0, 100.0};
    gravity_risk_summary_t rsum{};
    expect(gravity_plan_eval_var_cvar(losses.data(), nullptr, 4uz, 0.75, &rsum, scratch.data(),
                                      scratch.size()) == GRAVITY_PLAN_OK);
    expect(rsum.cvar >= rsum.var);

    const std::array<double, 3> ks = {0.6, 0.5, 0.4};
    double k_scale = 0.0;
    expect(gravity_plan_solve_keeney_raiffa_k(ks.data(), 3uz, &k_scale) == GRAVITY_PLAN_OK);
    expect(k_scale < 0.0 && k_scale > -1.0);
}

}  // namespace

int main() {
    try {
        test_u1_pareto_and_chebyshev();
        test_u2_u3_keeney_raiffa_matches_fixture();
        test_c1_c2_rockafellar_uryasev_cvar();
        test_v1_diagnostics_drift_and_a1_mpc();
        test_c_abi_phase5();
        std::println("PASS: test_risk_mpc (U1-U3, C1-C2, V1, A1, PredDiagnostics, CUSUM/PH, 0 hot-path heap allocs)");
        return 0;
    } catch (...) {
        return 1;
    }
}
