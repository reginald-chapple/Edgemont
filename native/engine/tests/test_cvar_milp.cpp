/// @file test_cvar_milp.cpp
/// @brief Unit tests for Rockafellar-Uryasev CVaR MILP optimization, EVPI fast-reject
/// gate, Sobol normal scenario generation, and comparative posture ranking via `planner_ffi.h`.

#include "planner_ffi.h"

#include <array>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <vector>

namespace {

void require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

void require_near(double actual, double expected, double tol, const char* msg) {
    if (!std::isfinite(actual) || std::abs(actual - expected) > tol) {
        std::fprintf(stderr, "FAIL: %s (actual=%.12g, expected=%.12g, tol=%.3g)\n",
                     msg, actual, expected, tol);
        std::exit(1);
    }
}

void test_cvar_milp_event_selection_and_envelopes() {
    // 3 candidate events: variables [d0, d1, d2 (Integer dollars), y0, y1, y2 (Binary)].
    // Budget <= 20, max_per_event = 10, min_per_event = 4 * y_i, max_picks = 2.
    constexpr size_t kN = 3;
    constexpr size_t kVars = 2 * kN;
    constexpr size_t kScenarios = 8;

    const std::array<double, kVars> c{0.18, 0.14, 0.10, 0.05, 0.05, 0.05};
    const std::array<double, kVars> lb{0.0, 0.0, 0.0, 0.0, 0.0, 0.0};
    const std::array<double, kVars> ub{10.0, 10.0, 10.0, 1.0, 1.0, 1.0};
    const std::array<uint8_t, kVars> kinds{1, 1, 1, 2, 2, 2};

    // Scenario losses per dollar deployed (event 0 has higher tail risk than event 1 & 2).
    const std::array<double, kScenarios * kVars> losses{
        // sc 0..7
         0.80,  0.30,  0.10, 0.0, 0.0, 0.0,
         0.60,  0.25,  0.10, 0.0, 0.0, 0.0,
         0.10,  0.10,  0.05, 0.0, 0.0, 0.0,
        -0.20, -0.15, -0.10, 0.0, 0.0, 0.0,
        -0.30, -0.20, -0.12, 0.0, 0.0, 0.0,
        -0.40, -0.25, -0.15, 0.0, 0.0, 0.0,
        -0.45, -0.30, -0.18, 0.0, 0.0, 0.0,
        -0.50, -0.35, -0.20, 0.0, 0.0, 0.0,
    };

    // Inequalities:
    // 0: d0 + d1 + d2 <= 20
    // 1: y0 + y1 + y2 <= 2
    // 2..4: d_i - 10 y_i <= 0
    // 5..7: 4 y_i - d_i <= 0
    constexpr size_t kIneq = 8;
    std::array<double, kIneq * kVars> ineq{};
    std::array<double, kIneq> rhs{};

    // Budget
    ineq[0 * kVars + 0] = 1.0;
    ineq[0 * kVars + 1] = 1.0;
    ineq[0 * kVars + 2] = 1.0;
    rhs[0] = 20.0;

    // Max picks <= 2
    ineq[1 * kVars + 3] = 1.0;
    ineq[1 * kVars + 4] = 1.0;
    ineq[1 * kVars + 5] = 1.0;
    rhs[1] = 2.0;

    // Linking bounds: 4*y_i <= d_i <= 10*y_i
    for (size_t i = 0; i < kN; ++i) {
        ineq[(2 + i) * kVars + i] = 1.0;
        ineq[(2 + i) * kVars + (kN + i)] = -10.0;
        rhs[2 + i] = 0.0;

        ineq[(5 + i) * kVars + i] = -1.0;
        ineq[(5 + i) * kVars + (kN + i)] = 4.0;
        rhs[5 + i] = 0.0;
    }

    std::array<double, kVars> x{};
    gravity_cvar_milp_result_t res{};
    const int32_t rc = gravity_plan_solve_cvar_milp(
        kVars, c.data(), lb.data(), ub.data(), kinds.data(),
        kScenarios, losses.data(), nullptr, nullptr,
        0.75, 0.25, 1, 9.0,
        kIneq, ineq.data(), rhs.data(), 4096,
        x.data(), &res);

    require(rc == GRAVITY_PLAN_OK, "CVaR MILP solved cleanly");
    require(res.is_optimal == 1, "CVaR MILP proven optimal");
    require(x[0] + x[1] + x[2] <= 20.0 + 1e-6, "budget respected");
    require(x[3] + x[4] + x[5] <= 2.0 + 1e-6, "max picks respected");
    require(res.cvar_alpha <= 9.0 + 1e-6, "hard CVaR cap respected");
    for (size_t i = 0; i < kN; ++i) {
        require(std::abs(x[i] - std::round(x[i])) <= 1e-6, "integer dollar envelope");
        require(std::abs(x[kN + i] - std::round(x[kN + i])) <= 1e-6, "binary indicator");
        if (x[kN + i] > 0.5) {
            require(x[i] >= 4.0 - 1e-6 && x[i] <= 10.0 + 1e-6, "active envelope within [4, 10]");
        } else {
            require(x[i] <= 1e-6, "inactive envelope is 0");
        }
    }
    require(res.expected_utility > 0.0, "positive expected utility");
}

void test_evpi_gate_and_sobol_normals() {
    // 2 alternatives x 4 scenarios:
    // alt 0: [10, 0, 10, 0] -> mean 5
    // alt 1: [0, 10, 0, 10] -> mean 5
    // perfect info: [10, 10, 10, 10] -> mean 10 -> EVPI = 5.
    const std::array<double, 8> utils{10.0, 0.0, 10.0, 0.0, 0.0, 10.0, 0.0, 10.0};
    gravity_evpi_report_t rep{};
    require(gravity_plan_eval_evpi_gate(utils.data(), 2, 4, 2.0, &rep) == GRAVITY_PLAN_OK,
            "evpi gate ok");
    require_near(rep.evpi, 5.0, 1e-12, "evpi == 5");
    require(rep.proceed_to_evsi == 1, "cost 2 < evpi 5 proceeds");

    require(gravity_plan_eval_evpi_gate(utils.data(), 2, 4, 6.0, &rep) == GRAVITY_PLAN_OK,
            "evpi reject ok");
    require(rep.proceed_to_evsi == 0, "cost 6 >= evpi 5 rejected");

    // Sobol normal matrix determinism & zero-mean sanity.
    constexpr size_t kS = 64;
    constexpr size_t kD = 4;
    std::vector<double> normals1(kS * kD, 0.0);
    std::vector<double> normals2(kS * kD, 0.0);
    require(gravity_plan_generate_sobol_normals(kS, kD, 42ULL, normals1.data()) == GRAVITY_PLAN_OK,
            "sobol normals 1 ok");
    require(gravity_plan_generate_sobol_normals(kS, kD, 42ULL, normals2.data()) == GRAVITY_PLAN_OK,
            "sobol normals 2 ok");
    double mean = 0.0;
    for (size_t i = 0; i < kS * kD; ++i) {
        require(std::isfinite(normals1[i]), "finite normal");
        require_near(normals1[i], normals2[i], 0.0, "deterministic sobol normals");
        mean += normals1[i];
    }
    mean /= static_cast<double>(kS * kD);
    require(std::abs(mean) < 0.2, "sobol normal mean near 0");
}

void test_rank_postures_firewall() {
    const std::array<gravity_posture_candidate_t, 3> cands{{
        {.candidate_id = 1, .expected_gain = 10.0, .stress_downside = 4.0, .diversification_score = 0.8, .feasible = 1},
        {.candidate_id = 2, .expected_gain = 16.0, .stress_downside = 6.0, .diversification_score = 0.9, .feasible = 1},
        {.candidate_id = 3, .expected_gain = 99.0, .stress_downside = 1.0, .diversification_score = 1.0, .feasible = 0},
    }};
    std::array<gravity_ranked_posture_t, 3> ranked{};
    uint32_t rec_idx = 99;
    require(gravity_plan_rank_postures(cands.data(), 3, 0.5, 0.3, 0.2, ranked.data(), &rec_idx) == GRAVITY_PLAN_OK,
            "rank postures ok");
    require(rec_idx == 1, "feasible posture 2 wins over infeasible posture 3");
    require(ranked[2].rank == 0 && ranked[2].feasible == 0, "infeasible posture segregated");
    require(ranked[1].rank == 1 && ranked[0].rank == 2, "feasible ranks 1 and 2");
}

}  // namespace

int main() {
    test_cvar_milp_event_selection_and_envelopes();
    test_evpi_gate_and_sobol_normals();
    test_rank_postures_firewall();
    std::printf("All CVaR MILP, EVPI, Sobol, and posture ranking tests passed.\n");
    return 0;
}
