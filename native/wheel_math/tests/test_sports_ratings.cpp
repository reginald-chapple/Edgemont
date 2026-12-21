/**
 * @file test_sports_ratings.cpp
 * @brief Native C++23 verification tests for Slice 2 (PDF Sections 2.1 Part 1 & 3.1).
 *
 * Verifies:
 * 1. PDF Section 3.1 worked 3-way soccer Bradley-Terry-Davidson benchmark and fair odds.
 * 2. Pythagorean Expectation (classic, Miller hockey beta = -0.5, NBA gamma = 16.5),
 *    Pythagenpat / Pythagenport dynamic exponents, and Log5 (neutral & home-biased).
 * 3. Elo, Glicko-1, and Glicko-2 quadrature predictive attenuation (p -> 0.5 as RD -> inf).
 * 4. Plackett-Luce outright win simplex and full 3! = 6 permutation probability sum == 1.0.
 * 5. Generalized Davidson 4-way overtime simplex coherence and nu == 0 reduction.
 */

#include "wheel_math/coherence.h"
#include "wheel_math/sports_ratings.h"

#include <algorithm>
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

void test_pdf_section_3_1_btd_soccer_benchmark() {
    // PDF Section 3.1: beta_A = 0.45, beta_B = 0.15, eta = 0.20, nu = 0.75.
    wheel_btd_result_t btd{};
    WHEEL_EXPECT(wheel_math_bradley_terry_davidson(0.45, 0.15, 0.20, 0.75, &btd) == WHEEL_OK);

    WHEEL_EXPECT_NEAR(btd.worth_home, 1.915541, 1e-6);
    WHEEL_EXPECT_NEAR(btd.worth_away, 1.161834, 1e-6);
    WHEEL_EXPECT_NEAR(btd.tie_term, 1.118869, 1e-6);
    WHEEL_EXPECT_NEAR(btd.partition_sum, 4.196244, 1e-6);

    WHEEL_EXPECT_NEAR(btd.prob_home_win, 0.456489, 1e-6);
    WHEEL_EXPECT_NEAR(btd.prob_draw, 0.266636, 1e-6);
    WHEEL_EXPECT_NEAR(btd.prob_away_win, 0.276875, 1e-6);
    WHEEL_EXPECT_NEAR(btd.prob_home_win + btd.prob_draw + btd.prob_away_win, 1.0, 1e-15);

    // Verify fair zero-margin odds from PDF Section 3.1 table (p. 36).
    wheel_fair_odds_t odds_w{};
    wheel_fair_odds_t odds_d{};
    wheel_fair_odds_t odds_l{};
    WHEEL_EXPECT(wheel_math_probability_to_odds(btd.prob_home_win, &odds_w) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_probability_to_odds(btd.prob_draw, &odds_d) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_probability_to_odds(btd.prob_away_win, &odds_l) == WHEEL_OK);

    WHEEL_EXPECT_NEAR(odds_w.decimal_odds, 2.191, 1e-3);
    WHEEL_EXPECT_NEAR(odds_d.decimal_odds, 3.750, 1e-3);
    WHEEL_EXPECT_NEAR(odds_l.decimal_odds, 3.612, 1e-3);
    WHEEL_EXPECT_NEAR(odds_w.american_odds, 119.06, 0.02);
    WHEEL_EXPECT_NEAR(odds_d.american_odds, 275.04, 0.02);
    WHEEL_EXPECT_NEAR(odds_l.american_odds, 261.17, 0.02);

    // Evenly matched competitors: draw peaks at nu / (2 + nu) = 0.75 / 2.75 = 27.2727% (PDF p. 13).
    wheel_btd_result_t even{};
    WHEEL_EXPECT(wheel_math_bradley_terry_davidson(0.0, 0.0, 0.0, 0.75, &even) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(even.prob_draw, 0.75 / 2.75, 1e-15);
    WHEEL_EXPECT_NEAR(even.prob_home_win, even.prob_away_win, 1e-15);

    // nu == 0 reduces to binary Bradley-Terry.
    wheel_btd_result_t no_draw{};
    WHEEL_EXPECT(wheel_math_bradley_terry_davidson(0.45, 0.15, 0.20, 0.0, &no_draw) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(no_draw.prob_draw, 0.0, 1e-15);
    WHEEL_EXPECT_NEAR(no_draw.prob_home_win, 1.0 / (1.0 + std::exp(-0.5)), 1e-15);
}

void test_power_laws_and_log5() {
    // Classic MLB Pythagorean with gamma = 2.0: 800^2 / (800^2 + 600^2) = 64 / 100 = 0.64.
    double p_mlb = 0.0;
    WHEEL_EXPECT(wheel_math_pythagorean_expectation(800.0, 600.0, 2.0, 0.0, &p_mlb) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_mlb, 0.64, 1e-15);

    // High-exponent NBA (gamma = 16.5) must not overflow.
    double p_nba = 0.0;
    WHEEL_EXPECT(wheel_math_pythagorean_expectation(9200.0, 8800.0, 16.5, 0.0, &p_nba) == WHEEL_OK);
    WHEEL_EXPECT(p_nba > 0.5 && p_nba < 1.0);

    // NHL translated Weibull beta = -0.5 allows 0 goals against in per-game edge case.
    double p_nhl = 0.0;
    WHEEL_EXPECT(wheel_math_pythagorean_expectation(3.0, 0.0, 2.05, -0.5, &p_nhl) == WHEEL_OK);
    WHEEL_EXPECT(p_nhl > 0.9 && p_nhl < 1.0);

    // Pythagenpat passes through gamma = 1 at 1 run per game (PDF p. 9).
    double g_pat = 0.0;
    WHEEL_EXPECT(wheel_math_pythagenpat_exponent(10.0, 6.0, 16.0, &g_pat) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(g_pat, 1.0, 1e-15);

    // Pythagenport at 10 runs per game: 1.50 * log10(10) + 0.45 = 1.95.
    double g_port = 0.0;
    WHEEL_EXPECT(wheel_math_pythagenport_exponent(50.0, 50.0, 10.0, &g_port) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(g_port, 1.95, 1e-15);

    // Pythagenport rejects ultra-low RPG where gamma <= 0.
    WHEEL_EXPECT(wheel_math_pythagenport_exponent(1.0, 1.0, 10.0, &g_port) == WHEEL_ERR_DOMAIN);

    // Log5 neutral venue (h = 0.5): p_A = 0.6, p_B = 0.5 -> 0.6.
    double p_log5 = 0.0;
    WHEEL_EXPECT(wheel_math_log5(0.6, 0.5, 0.5, &p_log5) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_log5, 0.6, 1e-15);

    // Log5 equal teams with home-field win rate h = 0.54 -> 0.54.
    WHEEL_EXPECT(wheel_math_log5(0.6, 0.6, 0.54, &p_log5) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_log5, 0.54, 1e-15);
}

void test_elo_glicko_and_plackett_luce() {
    // Elo: +400 rating edge -> 10 / 11.
    double p_elo = 0.0;
    WHEEL_EXPECT(wheel_math_elo_win_probability(1900.0, 1500.0, 400.0, &p_elo) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_elo, 10.0 / 11.0, 1e-15);

    // Glicko-1 with RD = 0 reduces exactly to Elo.
    double p_g1_zero = 0.0;
    WHEEL_EXPECT(wheel_math_glicko1_win_probability(1900.0, 0.0, 1500.0, 0.0, &p_g1_zero) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_g1_zero, p_elo, 1e-15);

    // Glicko-2 attenuates toward 0.50 as either player's RD grows large.
    double p_g2_tight = 0.0;
    double p_g2_wide = 0.0;
    WHEEL_EXPECT(wheel_math_glicko2_win_probability(1800.0, 30.0, 0.06, 1500.0, 30.0, 0.06, &p_g2_tight) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_glicko2_win_probability(1800.0, 350.0, 0.06, 1500.0, 30.0, 0.06, &p_g2_wide) == WHEEL_OK);
    WHEEL_EXPECT(p_g2_tight > p_g2_wide && p_g2_wide > 0.5);

    // Plackett-Luce: sum of probabilities over all 3! = 6 complete rank orderings == 1.0.
    const std::array<double, 3> betas{0.8, 0.2, -0.5};
    std::array<std::size_t, 3> perm{0UZ, 1UZ, 2UZ};
    double perm_sum = 0.0;
    do {
        double p_rank = 0.0;
        WHEEL_EXPECT(wheel_math_plackett_luce_ranking_prob(betas.data(), 3UZ, perm.data(), &p_rank) == WHEEL_OK);
        perm_sum += p_rank;
    } while (std::next_permutation(perm.begin(), perm.end()));
    WHEEL_EXPECT_NEAR(perm_sum, 1.0, 1e-15);

    // Duplicate index in permutation rejected.
    const std::array<std::size_t, 3> bad_perm{0UZ, 0UZ, 2UZ};
    double p_bad = 0.0;
    WHEEL_EXPECT(wheel_math_plackett_luce_ranking_prob(betas.data(), 3UZ, bad_perm.data(), &p_bad) ==
                 WHEEL_ERR_DOMAIN);

    // 4-way Generalized Davidson simplex coherence.
    wheel_davidson4_result_t d4{};
    WHEEL_EXPECT(wheel_math_davidson_four_way(0.4, 0.1, 0.15, 0.35, &d4) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(d4.prob_reg_win + d4.prob_ot_win + d4.prob_ot_loss + d4.prob_reg_loss, 1.0, 1e-15);
    WHEEL_EXPECT(d4.prob_reg_win > d4.prob_reg_loss);
    WHEEL_EXPECT(d4.prob_ot_win > d4.prob_ot_loss);
}

} // namespace

int main() {
    test_pdf_section_3_1_btd_soccer_benchmark();
    test_power_laws_and_log5();
    test_elo_glicko_and_plackett_luce();

    if (g_failures > 0) {
        std::fprintf(stderr, "wheel_math_sports_ratings_tests: %d failure(s)\n", g_failures);
        return 1;
    }

    std::printf("wheel_math_sports_ratings_tests: all Slice 2 tests passed.\n");
    return 0;
}
