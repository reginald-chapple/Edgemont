/// @file test_cvar_milp.cpp
/// @brief Unit tests for Rockafellar-Uryasev CVaR MILP optimization, EVPI fast-reject
/// gate, Sobol normal scenario generation, and comparative posture ranking via `planner_ffi.h`.

#include "planner_ffi.h"
#include "test_harness.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <print>
#include <vector>

namespace {

using gravity::test::expect;
using gravity::test::expect_near;

void test_cvar_milp_event_selection_and_envelopes() {
    // 3 candidate events: variables [d0, d1, d2 (Integer dollars), y0, y1, y2 (Binary)].
    // Budget <= 20, max_per_event = 10, min_per_event = 4 * y_i, max_picks = 2.
    constexpr std::size_t num_events = 3uz;
    constexpr std::size_t num_vars = 2uz * num_events;
    constexpr std::size_t num_scenarios = 8uz;

    const std::array<double, num_vars> c{0.18, 0.14, 0.10, 0.05, 0.05, 0.05};
    const std::array<double, num_vars> lb{0.0, 0.0, 0.0, 0.0, 0.0, 0.0};
    const std::array<double, num_vars> ub{10.0, 10.0, 10.0, 1.0, 1.0, 1.0};
    const std::array<std::uint8_t, num_vars> kinds{1U, 1U, 1U, 2U, 2U, 2U};

    // Scenario losses per dollar deployed (event 0 has higher tail risk than event 1 & 2).
    const std::array<double, num_scenarios * num_vars> losses{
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
    constexpr std::size_t num_ineq = 8uz;
    std::array<double, num_ineq * num_vars> ineq{};
    std::array<double, num_ineq> rhs{};

    // Budget
    ineq[0uz * num_vars + 0uz] = 1.0;
    ineq[0uz * num_vars + 1uz] = 1.0;
    ineq[0uz * num_vars + 2uz] = 1.0;
    rhs[0] = 20.0;

    // Max picks <= 2
    ineq[1uz * num_vars + 3uz] = 1.0;
    ineq[1uz * num_vars + 4uz] = 1.0;
    ineq[1uz * num_vars + 5uz] = 1.0;
    rhs[1] = 2.0;

    // Linking bounds: 4*y_i <= d_i <= 10*y_i
    for (std::size_t i = 0uz; i < num_events; ++i) {
        ineq.at((2uz + i) * num_vars + i) = 1.0;
        ineq.at((2uz + i) * num_vars + (num_events + i)) = -10.0;
        rhs.at(2uz + i) = 0.0;

        ineq.at((5uz + i) * num_vars + i) = -1.0;
        ineq.at((5uz + i) * num_vars + (num_events + i)) = 4.0;
        rhs.at(5uz + i) = 0.0;
    }

    std::array<double, num_vars> x{};
    gravity_cvar_milp_result_t res{};
    const std::int32_t rc = gravity_plan_solve_cvar_milp(
        num_vars, c.data(), lb.data(), ub.data(), kinds.data(),
        num_scenarios, losses.data(), nullptr, nullptr,
        0.75, 0.25, 1, 9.0,
        num_ineq, ineq.data(), rhs.data(), 4096U,
        x.data(), &res);

    expect(rc == GRAVITY_PLAN_OK, "CVaR MILP solved cleanly");
    expect(res.is_optimal == 1, "CVaR MILP proven optimal");
    expect(x[0] + x[1] + x[2] <= 20.0 + 1e-6, "budget respected");
    expect(x[3] + x[4] + x[5] <= 2.0 + 1e-6, "max picks respected");
    expect(res.cvar_alpha <= 9.0 + 1e-6, "hard CVaR cap respected");
    for (std::size_t i = 0uz; i < num_events; ++i) {
        expect(std::abs(x.at(i) - std::round(x.at(i))) <= 1e-6, "integer dollar envelope");
        expect(std::abs(x.at(num_events + i) - std::round(x.at(num_events + i))) <= 1e-6,
               "binary indicator");
        if (x.at(num_events + i) > 0.5) {
            expect(x.at(i) >= 4.0 - 1e-6 && x.at(i) <= 10.0 + 1e-6, "active envelope within [4, 10]");
        } else {
            expect(x.at(i) <= 1e-6, "inactive envelope is 0");
        }
    }
    expect(res.expected_utility > 0.0, "positive expected utility");
}

void test_evpi_gate_and_sobol_normals() {
    // 2 alternatives x 4 scenarios:
    // alt 0: [10, 0, 10, 0] -> mean 5
    // alt 1: [0, 10, 0, 10] -> mean 5
    // perfect info: [10, 10, 10, 10] -> mean 10 -> EVPI = 5.
    const std::array<double, 8> utils{10.0, 0.0, 10.0, 0.0, 0.0, 10.0, 0.0, 10.0};
    gravity_evpi_report_t rep{};
    expect(gravity_plan_eval_evpi_gate(utils.data(), 2uz, 4uz, 2.0, &rep) == GRAVITY_PLAN_OK,
           "evpi gate ok");
    expect_near(rep.evpi, 5.0, 1e-12, "evpi == 5");
    expect(rep.proceed_to_evsi == 1, "cost 2 < evpi 5 proceeds");

    expect(gravity_plan_eval_evpi_gate(utils.data(), 2uz, 4uz, 6.0, &rep) == GRAVITY_PLAN_OK,
           "evpi reject ok");
    expect(rep.proceed_to_evsi == 0, "cost 6 >= evpi 5 rejected");

    // Sobol normal matrix determinism & zero-mean sanity.
    constexpr std::size_t num_samples = 64uz;
    constexpr std::size_t num_dims = 4uz;
    std::vector<double> normals1(num_samples * num_dims, 0.0);
    std::vector<double> normals2(num_samples * num_dims, 0.0);
    expect(gravity_plan_generate_sobol_normals(num_samples, num_dims, 42ULL, normals1.data()) ==
               GRAVITY_PLAN_OK,
           "sobol normals 1 ok");
    expect(gravity_plan_generate_sobol_normals(num_samples, num_dims, 42ULL, normals2.data()) ==
               GRAVITY_PLAN_OK,
           "sobol normals 2 ok");
    double mean = 0.0;
    for (std::size_t i = 0uz; i < num_samples * num_dims; ++i) {
        expect(std::isfinite(normals1[i]), "finite normal");
        expect_near(normals1[i], normals2[i], 0.0, "deterministic sobol normals");
        mean += normals1[i];
    }
    mean /= static_cast<double>(num_samples * num_dims);
    expect(std::abs(mean) < 0.2, "sobol normal mean near 0");
}

void test_rank_postures_firewall() {
    const std::array<gravity_posture_candidate_t, 3> cands{{
        {.candidate_id = 1ULL, .expected_gain = 10.0, .stress_downside = 4.0, .diversification_score = 0.8, .feasible = 1},
        {.candidate_id = 2ULL, .expected_gain = 16.0, .stress_downside = 6.0, .diversification_score = 0.9, .feasible = 1},
        {.candidate_id = 3ULL, .expected_gain = 99.0, .stress_downside = 1.0, .diversification_score = 1.0, .feasible = 0},
    }};
    std::array<gravity_ranked_posture_t, 3> ranked{};
    std::uint32_t rec_idx = 99U;
    expect(gravity_plan_rank_postures(cands.data(), 3uz, 0.5, 0.3, 0.2, ranked.data(), &rec_idx) ==
               GRAVITY_PLAN_OK,
           "rank postures ok");
    expect(rec_idx == 1U, "feasible posture 2 wins over infeasible posture 3");
    expect(ranked[2].rank == 0U && ranked[2].feasible == 0, "infeasible posture segregated");
    expect(ranked[1].rank == 1U && ranked[0].rank == 2U, "feasible ranks 1 and 2");
}

}  // namespace

int main() {
    try {
        test_cvar_milp_event_selection_and_envelopes();
        test_evpi_gate_and_sobol_normals();
        test_rank_postures_firewall();
        std::println("All CVaR MILP, EVPI, Sobol, and posture ranking tests passed.");
        return 0;
    } catch (...) {
        return 1;
    }
}
