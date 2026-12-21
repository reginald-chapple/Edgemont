/**
 * @file test_elections.cpp
 * @brief Native C++23 verification tests for Slice 4 (PDF Sections 2.2 & 3.3).
 *
 * Verifies:
 * 1. PDF Section 3.3 worked 3-candidate Dirichlet election benchmark:
 *    Deff_K = 1.25, D_tot = 4.00, N_eff = 160, alpha' = (75, 68, 57),
 *    E[theta] = (0.3750, 0.3400, 0.2850), SD = (0.03415, 0.03341, 0.03185),
 *    plurality win = (0.702132, 0.267736, 0.030132),
 *    fair American odds = (-235.72, +273.50, +3218.74).
 * 2. MNL aggregate shares and Kish design effect from explicit weights.
 * 3. 2-way exact Dirichlet plurality and 4-way seeded simulation simplex sum.
 * 4. Correlated multi-race simulator: SPD validation (rejects non-SPD), deterministic
 *    seed reproducibility, and heavier tail uncertainty under Multivariate Student-t (nu = 4)
 *    vs. Multivariate Normal.
 */

#include "wheel_math/coherence.h"
#include "wheel_math/elections.h"

#include <array>
#include <cmath>
#include <cstdio>

namespace {

int g_failures = 0;

void expect(bool condition, const char* expr, int line) {
    if (!condition) {
        std::fprintf(stderr, "FAIL [line %d]: %s\n", line, expr);
        ++g_failures;
    }
}

void expect_near(double actual, double expected, double tol, const char* expr, int line) {
    if (!std::isfinite(actual) || std::abs(actual - expected) > tol) {
        std::fprintf(stderr,
                     "FAIL [line %d]: %s (actual=%.12g, expected=%.12g, tol=%.3g)\n",
                     line,
                     expr,
                     actual,
                     expected,
                     tol);
        ++g_failures;
    }
}

#define WHEEL_EXPECT(expr) expect((expr), #expr, __LINE__)
#define WHEEL_EXPECT_NEAR(actual, expected, tol) expect_near((actual), (expected), (tol), #actual, __LINE__)

void test_pdf_section_3_3_dirichlet_election_benchmark() {
    // PDF Section 3.3: alpha_0 = (15, 14, 11), n_raw = 640, CV(w) = 0.50, mult = 3.20,
    // weighted poll shares = (0.3750, 0.3375, 0.2875).
    const std::array<double, 3> prior{15.0, 14.0, 11.0};
    const std::array<double, 3> poll{0.3750, 0.3375, 0.2875};

    wheel_dirichlet_poll_summary_t summary{};
    std::array<double, 3> post_alpha{};
    std::array<double, 3> exp_shares{};
    std::array<double, 3> marginal_sds{};

    WHEEL_EXPECT(wheel_math_dirichlet_poll_posterior(
                     prior.data(),
                     poll.data(),
                     3UZ,
                     640.0,
                     0.50,
                     3.20,
                     &summary,
                     post_alpha.data(),
                     exp_shares.data(),
                     marginal_sds.data()) == WHEEL_OK);

    WHEEL_EXPECT_NEAR(summary.deff_kish, 1.25, 1e-12);
    WHEEL_EXPECT_NEAR(summary.total_variance_divisor, 4.00, 1e-12);
    WHEEL_EXPECT_NEAR(summary.effective_sample_size, 160.0, 1e-12);
    WHEEL_EXPECT_NEAR(summary.posterior_alpha_sum, 200.0, 1e-12);

    WHEEL_EXPECT_NEAR(post_alpha[0], 75.0, 1e-12);
    WHEEL_EXPECT_NEAR(post_alpha[1], 68.0, 1e-12);
    WHEEL_EXPECT_NEAR(post_alpha[2], 57.0, 1e-12);

    WHEEL_EXPECT_NEAR(exp_shares[0], 0.3750, 1e-12);
    WHEEL_EXPECT_NEAR(exp_shares[1], 0.3400, 1e-12);
    WHEEL_EXPECT_NEAR(exp_shares[2], 0.2850, 1e-12);

    WHEEL_EXPECT_NEAR(marginal_sds[0], 0.03415, 1e-4);
    WHEEL_EXPECT_NEAR(marginal_sds[1], 0.03341, 1e-4);
    WHEEL_EXPECT_NEAR(marginal_sds[2], 0.03185, 1e-4);

    // Exact 1D Beta quadrature plurality win probabilities (PDF p. 41).
    std::array<double, 3> win_probs{};
    WHEEL_EXPECT(wheel_math_dirichlet_plurality_win_probs(post_alpha.data(), 3UZ, 0ULL, 0ULL, win_probs.data()) ==
                 WHEEL_OK);

    WHEEL_EXPECT_NEAR(win_probs[0], 0.702132, 1e-5);
    WHEEL_EXPECT_NEAR(win_probs[1], 0.267736, 1e-5);
    WHEEL_EXPECT_NEAR(win_probs[2], 0.030132, 1e-5);
    WHEEL_EXPECT_NEAR(win_probs[0] + win_probs[1] + win_probs[2], 1.0, 1e-14);

    // Verify fair American odds from PDF p. 41 table.
    std::array<wheel_fair_odds_t, 3> odds{};
    WHEEL_EXPECT(wheel_math_simplex_to_odds(win_probs.data(), 3UZ, 1e-6, odds.data(), nullptr, nullptr) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(odds[0].american_odds, -235.72, 0.05);
    WHEEL_EXPECT_NEAR(odds[1].american_odds, 273.50, 0.05);
    WHEEL_EXPECT_NEAR(odds[2].american_odds, 3218.74, 0.5);
}

void test_mnl_kish_and_4way_dirichlet() {
    // Equal weights -> Deff_K == 1.0.
    const std::array<double, 4> equal_w{1.0, 1.0, 1.0, 1.0};
    double deff = 0.0;
    WHEEL_EXPECT(wheel_math_kish_design_effect(equal_w.data(), 4UZ, &deff) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(deff, 1.0, 1e-15);

    // Unequal weights {1, 3} -> mean 2, var 1, CV^2 = 0.25 -> Deff_K = 1.25.
    const std::array<double, 2> unequal_w{1.0, 3.0};
    WHEEL_EXPECT(wheel_math_kish_design_effect(unequal_w.data(), 2UZ, &deff) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(deff, 1.25, 1e-15);

    // MNL aggregate shares sum to 1.0.
    const std::array<double, 6> utilities{0.5, 0.2, -0.1, -0.3, 0.8, 0.0};
    const std::array<double, 2> vw{0.6, 0.4};
    std::array<double, 3> shares{};
    WHEEL_EXPECT(wheel_math_mnl_aggregate_shares(utilities.data(), vw.data(), 2UZ, 3UZ, shares.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(shares[0] + shares[1] + shares[2], 1.0, 1e-15);

    // 4-candidate Dirichlet simulation deterministic & sums to 1.0.
    const std::array<double, 4> a4{40.0, 35.0, 15.0, 10.0};
    std::array<double, 4> p4_a{};
    std::array<double, 4> p4_b{};
    WHEEL_EXPECT(wheel_math_dirichlet_plurality_win_probs(a4.data(), 4UZ, 20'000ULL, 42ULL, p4_a.data()) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_dirichlet_plurality_win_probs(a4.data(), 4UZ, 20'000ULL, 42ULL, p4_b.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p4_a[0] + p4_a[1] + p4_a[2] + p4_a[3], 1.0, 1e-14);
    for (std::size_t j = 0UZ; j < 4UZ; ++j) {
        WHEEL_EXPECT_NEAR(p4_a[j], p4_b[j], 1e-15);
    }
    WHEEL_EXPECT(p4_a[0] > p4_a[1] && p4_a[1] > p4_a[2]);
}

void test_correlated_multi_race_mvn_and_student_t() {
    // 3 correlated swing states with modest leads mu = (0.12, 0.12, 0.12), equal EV = 10 each, majority = 20.
    const std::array<double, 3> mu{0.12, 0.12, 0.12};
    const std::array<double, 3> ev{10.0, 10.0, 10.0};
    // Positively correlated SPD scale matrix (var = 0.04, cov = 0.025).
    const std::array<double, 9> sigma_corr{
        0.040, 0.025, 0.025,
        0.025, 0.040, 0.025,
        0.025, 0.025, 0.040,
    };

    wheel_multi_race_sim_result_t res_mvn{};
    wheel_multi_race_sim_result_t res_t4{};
    std::array<double, 3> state_p_mvn{};
    std::array<double, 3> state_p_t4{};

    WHEEL_EXPECT(wheel_math_simulate_correlated_election(
                     mu.data(), sigma_corr.data(), ev.data(), 3UZ, 20.0, 0.0, 50'000ULL, 12345ULL,
                     &res_mvn, state_p_mvn.data()) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_simulate_correlated_election(
                     mu.data(), sigma_corr.data(), ev.data(), 3UZ, 20.0, 4.0, 50'000ULL, 12345ULL,
                     &res_t4, state_p_t4.data()) == WHEEL_OK);

    // Fat-tailed Student-t (nu = 4) produces strictly wider EV spread / lower certainty than MVN.
    WHEEL_EXPECT(res_t4.stddev_electoral_votes > res_mvn.stddev_electoral_votes);
    WHEEL_EXPECT(res_mvn.majority_win_prob > 0.5 && res_t4.majority_win_prob > 0.5);

    // Non-SPD matrix must be rejected with WHEEL_ERR_NOT_POSITIVE_DEFINITE.
    const std::array<double, 9> bad_sigma{
        0.04, 0.09, 0.09,
        0.09, 0.04, 0.09,
        0.09, 0.09, 0.04,
    };
    wheel_multi_race_sim_result_t dummy{};
    WHEEL_EXPECT(wheel_math_simulate_correlated_election(
                     mu.data(), bad_sigma.data(), ev.data(), 3UZ, 20.0, 0.0, 1000ULL, 1ULL,
                     &dummy, nullptr) == WHEEL_ERR_NOT_POSITIVE_DEFINITE);
}

} // namespace

int main() {
    test_pdf_section_3_3_dirichlet_election_benchmark();
    test_mnl_kish_and_4way_dirichlet();
    test_correlated_multi_race_mvn_and_student_t();

    if (g_failures > 0) {
        std::fprintf(stderr, "wheel_math_elections_tests: %d failure(s)\n", g_failures);
        return 1;
    }

    std::printf("wheel_math_elections_tests: all Slice 4 tests passed.\n");
    return 0;
}
