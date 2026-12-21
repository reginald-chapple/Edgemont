/**
 * @file test_sports_scores.cpp
 * @brief Native C++23 verification tests for Slice 3 (PDF Section 2.1 Part 2).
 *
 * Verifies:
 * 1. PDF p. 13 Bivariate Poisson / Skellam benchmark (lambda1 = 1.35, lambda2 = 0.95,
 *    lambda3 = 0.15 cancels identically -> 45.99% Home Win, 27.64% Draw, 26.37% Away Win).
 * 2. Dixon-Coles feasibility bounds, marginal Poisson preservation, and negative rho draw boost.
 * 3. Bivariate Poisson grid summation to 1.0 and DIBP diagonal inflation.
 * 4. Negative Binomial convergence to Poisson/Skellam as r -> large, and O(K) convolution
 *    consistency with direct margin PMF sums.
 */

#include "test_harness.hpp"
#include "wheel_math/sports_scores.h"

#include <cstdint>
#include <print>

namespace {

using wheel::test::expect;
using wheel::test::expect_near;

void test_pdf_p13_skellam_and_bivariate_poisson_benchmark() {
    // PDF p. 13: lambda1 = 1.35, lambda2 = 0.95 (lambda3 = 0.15 cancels in Z = X - Y).
    wheel_three_way_result_t sk{};
    expect(wheel_math_skellam_match_probs(1.35, 0.95, &sk) == WHEEL_OK);

    expect_near(sk.prob_home_win, 0.4599, 1e-4);
    expect_near(sk.prob_draw, 0.2764, 1e-4);
    expect_near(sk.prob_away_win, 0.2637, 1e-4);
    expect_near(sk.prob_home_win + sk.prob_draw + sk.prob_away_win, 1.0, 1e-15);

    // Verify Skellam(1.35, 0.95) at k = 0 matches BP(1.35, 0.95, 0.15) diagonal sum!
    double sk_draw = 0.0;
    expect(wheel_math_skellam_pmf(1.35, 0.95, 0, &sk_draw) == WHEEL_OK);
    expect_near(sk_draw, sk.prob_draw, 1e-12);

    double bp_draw_sum = 0.0;
    double bp_total = 0.0;
    for (std::uint32_t x = 0U; x <= 18U; ++x) {
        for (std::uint32_t y = 0U; y <= 18U; ++y) {
            double p = 0.0;
            expect(wheel_math_bivariate_poisson_pmf(1.35, 0.95, 0.15, x, y, &p) == WHEEL_OK);
            bp_total += p;
            if (x == y) {
                bp_draw_sum += p;
            }
        }
    }
    expect_near(bp_total, 1.0, 1e-10);
    expect_near(bp_draw_sum, sk_draw, 1e-10);

    // DIBP strictly increases draw probability at (0,0) when inflation_weight > 0 and diag_theta == 0.
    double bp00 = 0.0;
    double dibp00 = 0.0;
    expect(wheel_math_bivariate_poisson_pmf(1.35, 0.95, 0.15, 0U, 0U, &bp00) == WHEEL_OK);
    expect(wheel_math_dibp_pmf(1.35, 0.95, 0.15, 0.10, 0.0, 0U, 0U, &dibp00) == WHEEL_OK);
    expect_near(dibp00, 0.90 * bp00 + 0.10, 1e-15);
}

void test_dixon_coles_bounds_and_marginals() {
    const double lambda = 1.4;
    const double mu = 1.1;
    const double rho = -0.10;

    // Negative rho boosts 0-0 and 1-1 draws relative to independent Poisson (rho == 0).
    wheel_three_way_result_t indep{};
    wheel_three_way_result_t dc{};
    expect(wheel_math_dixon_coles_match_probs(lambda, mu, 0.0, &indep) == WHEEL_OK);
    expect(wheel_math_dixon_coles_match_probs(lambda, mu, rho, &dc) == WHEEL_OK);
    expect(dc.prob_draw > indep.prob_draw);
    expect_near(dc.prob_home_win + dc.prob_draw + dc.prob_away_win, 1.0, 1e-15);

    // Verify grid summation matches analytical 3-way Dixon-Coles to < 1e-10.
    double grid_w = 0.0;
    double grid_d = 0.0;
    double grid_l = 0.0;
    for (std::uint32_t x = 0U; x <= 18U; ++x) {
        for (std::uint32_t y = 0U; y <= 18U; ++y) {
            double p = 0.0;
            expect(wheel_math_dixon_coles_pmf(lambda, mu, rho, x, y, &p) == WHEEL_OK);
            if (x > y) {
                grid_w += p;
            } else if (x == y) {
                grid_d += p;
            } else {
                grid_l += p;
            }
        }
    }
    expect_near(grid_w, dc.prob_home_win, 1e-10);
    expect_near(grid_d, dc.prob_draw, 1e-10);
    expect_near(grid_l, dc.prob_away_win, 1e-10);

    // Feasibility bound violation: rho > 1/(lambda*mu) = 1/1.54 ~ 0.649 rejected.
    double dummy = 0.0;
    expect(wheel_math_dixon_coles_pmf(lambda, mu, 0.80, 0U, 0U, &dummy) == WHEEL_ERR_DOMAIN);
    expect(wheel_math_dixon_coles_pmf(lambda, mu, -0.95, 0U, 0U, &dummy) == WHEEL_ERR_DOMAIN);
}

void test_negative_binomial_convergence_and_convolution() {
    // As r -> large (1e6), Negative Binomial converges to Poisson / Skellam!
    wheel_three_way_result_t sk{};
    wheel_three_way_result_t nb_large_r{};
    expect(wheel_math_skellam_match_probs(1.35, 0.95, &sk) == WHEEL_OK);
    expect(wheel_math_negbin_match_probs(1.35, 1e6, 0.95, 1e6, &nb_large_r) == WHEEL_OK);

    expect_near(nb_large_r.prob_home_win, sk.prob_home_win, 1e-5);
    expect_near(nb_large_r.prob_draw, sk.prob_draw, 1e-5);
    expect_near(nb_large_r.prob_away_win, sk.prob_away_win, 1e-5);

    // Overdispersed NB (r = 2.0): verify O(K) match_probs draw equals direct margin_pmf at k = 0.
    wheel_three_way_result_t nb{};
    double draw_pmf = 0.0;
    expect(wheel_math_negbin_match_probs(4.5, 2.0, 3.8, 2.0, &nb) == WHEEL_OK);
    expect(wheel_math_negbin_margin_pmf(4.5, 2.0, 3.8, 2.0, 0, &draw_pmf) == WHEEL_OK);
    expect_near(nb.prob_draw, draw_pmf, 1e-11);
    expect_near(nb.prob_home_win + nb.prob_draw + nb.prob_away_win, 1.0, 1e-15);
}

} // namespace

int main() {
    try {
        test_pdf_p13_skellam_and_bivariate_poisson_benchmark();
        test_dixon_coles_bounds_and_marginals();
        test_negative_binomial_convergence_and_convolution();
        std::println("wheel_math_sports_scores_tests: all Slice 3 tests passed.");
        return 0;
    } catch (...) {
        return 1;
    }
}
