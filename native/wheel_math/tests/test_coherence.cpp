/**
 * @file test_coherence.cpp
 * @brief Native C++23 verification tests for Slice 1 (PDF Section 2.6).
 *
 * Verifies:
 * 1. Luce normalization & subset conditioning invariants.
 * 2. Shifted LSE Softmax overflow/underflow immunity at extreme logits (+/-1000).
 * 3. Aitchison `alr` / `alr^-1` and orthonormal Helmert `ilr` / `ilr^-1` round-trips
 *    and Aitchison isometry.
 * 4. Fair zero-margin Decimal, Fractional, and American odds bijections & PDF Section 3
 *    odds consistency.
 * 5. Multi-Class Brier Score (2x binary convention), Binary Brier Score, Categorical
 *    Log-Loss, closed-form Gaussian CRPS, and tabulated CDF grid CRPS agreement.
 */

#include "wheel_math/coherence.h"

#include <boost/math/distributions/normal.hpp>

#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <limits>
#include <vector>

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

void test_luce_and_subset_conditioning() {
    const std::array<double, 3> worths{2.0, 3.0, 5.0};
    std::array<double, 3> probs{};
    WHEEL_EXPECT(wheel_math_luce_normalize(worths.data(), worths.size(), probs.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(probs[0], 0.2, 1e-15);
    WHEEL_EXPECT_NEAR(probs[1], 0.3, 1e-15);
    WHEEL_EXPECT_NEAR(probs[2], 0.5, 1e-15);

    // Condition onto {0, 1} (excluding outcome 2): ratios 0.2 / 0.3 preserved -> 0.4, 0.6, 0.0.
    const std::array<uint8_t, 3> mask{1U, 1U, 0U};
    std::array<double, 3> cond{};
    WHEEL_EXPECT(wheel_math_luce_condition_subset(probs.data(), probs.size(), mask.data(), cond.data()) ==
                 WHEEL_OK);
    WHEEL_EXPECT_NEAR(cond[0], 0.4, 1e-15);
    WHEEL_EXPECT_NEAR(cond[1], 0.6, 1e-15);
    WHEEL_EXPECT_NEAR(cond[2], 0.0, 1e-15);

    // Domain guards: non-positive worth, empty subset.
    const std::array<double, 2> bad_worths{1.0, 0.0};
    std::array<double, 2> out2{};
    WHEEL_EXPECT(wheel_math_luce_normalize(bad_worths.data(), 2UZ, out2.data()) == WHEEL_ERR_DOMAIN);

    const std::array<uint8_t, 3> empty_mask{0U, 0U, 0U};
    WHEEL_EXPECT(wheel_math_luce_condition_subset(probs.data(), 3UZ, empty_mask.data(), cond.data()) ==
                 WHEEL_ERR_DOMAIN);
}

void test_softmax_lse_stability() {
    // Extreme logits that would overflow naive std::exp(1000.0) or underflow std::exp(-1000.0).
    const std::array<double, 3> huge_logits{1000.0, 1001.0, 1000.0};
    std::array<double, 3> probs{};
    double lse = 0.0;
    WHEEL_EXPECT(wheel_math_softmax(huge_logits.data(), 3UZ, 1.0, probs.data(), &lse) == WHEEL_OK);

    const double sum = probs[0] + probs[1] + probs[2];
    WHEEL_EXPECT_NEAR(sum, 1.0, 1e-15);
    WHEEL_EXPECT_NEAR(probs[0], probs[2], 1e-15);
    WHEEL_EXPECT_NEAR(lse, 1001.0 + std::log1p(2.0 * std::exp(-1.0)), 1e-12);

    // Invalid inverse temperature.
    WHEEL_EXPECT(wheel_math_softmax(huge_logits.data(), 3UZ, 0.0, probs.data(), nullptr) == WHEEL_ERR_DOMAIN);
    WHEEL_EXPECT(wheel_math_softmax(huge_logits.data(), 3UZ, -1.0, probs.data(), nullptr) == WHEEL_ERR_DOMAIN);
}

void test_alr_and_ilr_bijections() {
    const std::array<double, 4> p{0.15, 0.25, 0.35, 0.25};
    std::array<double, 3> alr{};
    std::array<double, 4> p_roundtrip{};

    WHEEL_EXPECT(wheel_math_alr_forward(p.data(), 4UZ, 0.0, alr.data()) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_alr_inverse(alr.data(), 3UZ, p_roundtrip.data()) == WHEEL_OK);
    for (std::size_t i = 0UZ; i < 4UZ; ++i) {
        WHEEL_EXPECT_NEAR(p_roundtrip[i], p[i], 1e-14);
    }

    // Orthonormal ilr round-trip and Aitchison norm preservation: ||ilr(p)||_2 == ||clr(p)||_2.
    std::array<double, 3> ilr{};
    WHEEL_EXPECT(wheel_math_ilr_forward(p.data(), 4UZ, 0.0, ilr.data()) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_ilr_inverse(ilr.data(), 3UZ, p_roundtrip.data()) == WHEEL_OK);
    for (std::size_t i = 0UZ; i < 4UZ; ++i) {
        WHEEL_EXPECT_NEAR(p_roundtrip[i], p[i], 1e-14);
    }

    const double mean_log = (std::log(p[0]) + std::log(p[1]) + std::log(p[2]) + std::log(p[3])) / 4.0;
    double clr_norm_sq = 0.0;
    for (const double pi : p) {
        const double d = std::log(pi) - mean_log;
        clr_norm_sq += d * d;
    }
    const double ilr_norm_sq = ilr[0] * ilr[0] + ilr[1] * ilr[1] + ilr[2] * ilr[2];
    WHEEL_EXPECT_NEAR(ilr_norm_sq, clr_norm_sq, 1e-14);

    // Boundary zero rejected without smoothing, accepted with smoothing_epsilon > 0.
    const std::array<double, 3> boundary_p{0.0, 0.5, 0.5};
    std::array<double, 2> out2{};
    WHEEL_EXPECT(wheel_math_alr_forward(boundary_p.data(), 3UZ, 0.0, out2.data()) == WHEEL_ERR_DOMAIN);
    WHEEL_EXPECT(wheel_math_alr_forward(boundary_p.data(), 3UZ, 1e-6, out2.data()) == WHEEL_OK);
}

void test_fair_odds_bijections() {
    // Even money p = 0.50 -> decimal 2.0, fractional 1.0, American +100.0.
    wheel_fair_odds_t even{};
    WHEEL_EXPECT(wheel_math_probability_to_odds(0.5, &even) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(even.decimal_odds, 2.0, 1e-15);
    WHEEL_EXPECT_NEAR(even.fractional_odds, 1.0, 1e-15);
    WHEEL_EXPECT_NEAR(even.american_odds, 100.0, 1e-15);

    // Favorite & underdog round-trips.
    const std::array<double, 4> test_probs{0.030132, 0.266636, 0.5, 0.702132};
    for (const double p : test_probs) {
        wheel_fair_odds_t odds{};
        WHEEL_EXPECT(wheel_math_probability_to_odds(p, &odds) == WHEEL_OK);

        double p_dec = 0.0;
        double p_frac = 0.0;
        double p_amer = 0.0;
        WHEEL_EXPECT(wheel_math_decimal_odds_to_probability(odds.decimal_odds, &p_dec) == WHEEL_OK);
        WHEEL_EXPECT(wheel_math_fractional_odds_to_probability(odds.fractional_odds, &p_frac) == WHEEL_OK);
        WHEEL_EXPECT(wheel_math_american_odds_to_probability(odds.american_odds, &p_amer) == WHEEL_OK);

        WHEEL_EXPECT_NEAR(p_dec, p, 1e-14);
        WHEEL_EXPECT_NEAR(p_frac, p, 1e-14);
        WHEEL_EXPECT_NEAR(p_amer, p, 1e-14);
    }

    // Domain rejections.
    double out = 0.0;
    WHEEL_EXPECT(wheel_math_american_odds_to_probability(50.0, &out) == WHEEL_ERR_DOMAIN);
    WHEEL_EXPECT(wheel_math_american_odds_to_probability(-99.9, &out) == WHEEL_ERR_DOMAIN);
    WHEEL_EXPECT(wheel_math_decimal_odds_to_probability(1.0, &out) == WHEEL_ERR_DOMAIN);
    WHEEL_EXPECT(wheel_math_fractional_odds_to_probability(0.0, &out) == WHEEL_ERR_DOMAIN);

    // Simplex-to-odds harmonic sum check (PDF Section 3.1 benchmark probabilities).
    const std::array<double, 3> simplex{0.456489, 0.266636, 0.276875};
    std::array<wheel_fair_odds_t, 3> simplex_odds{};
    double p_sum = 0.0;
    double imp_sum = 0.0;
    WHEEL_EXPECT(wheel_math_simplex_to_odds(simplex.data(), 3UZ, 1e-6, simplex_odds.data(), &p_sum, &imp_sum) ==
                 WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_sum, 1.0, 1e-12);
    WHEEL_EXPECT_NEAR(imp_sum, 1.0, 1e-12);
    WHEEL_EXPECT_NEAR(simplex_odds[0].american_odds, 119.063329, 1e-4);
}

void test_scoring_rules() {
    // Verify 2x scaling convention: BS_multi(n=2) == 2 * BS_binary.
    const std::array<double, 4> probs2{0.8, 0.2, 0.3, 0.7};
    const std::array<double, 4> outcomes2{1.0, 0.0, 0.0, 1.0};
    double bs_multi = 0.0;
    WHEEL_EXPECT(wheel_math_brier_multi(probs2.data(), outcomes2.data(), 2UZ, 2UZ, &bs_multi) == WHEEL_OK);

    const std::array<double, 2> p_bin{0.8, 0.3};
    const std::array<double, 2> o_bin{1.0, 0.0};
    double bs_bin = 0.0;
    WHEEL_EXPECT(wheel_math_brier_binary(p_bin.data(), o_bin.data(), 2UZ, &bs_bin) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(bs_multi, 2.0 * bs_bin, 1e-15);

    // Categorical Log-Loss.
    double log_loss = 0.0;
    WHEEL_EXPECT(wheel_math_log_loss(probs2.data(), outcomes2.data(), 2UZ, 2UZ, 0.0, &log_loss) == WHEEL_OK);
    const double expected_nll = -0.5 * (std::log(0.8) + std::log(0.7));
    WHEEL_EXPECT_NEAR(log_loss, expected_nll, 1e-15);

    // Zero probability on realized event fails when clamp == 0, succeeds when clamped.
    const std::array<double, 2> zero_p{0.0, 1.0};
    const std::array<double, 2> zero_o{1.0, 0.0};
    WHEEL_EXPECT(wheel_math_log_loss(zero_p.data(), zero_o.data(), 1UZ, 2UZ, 0.0, &log_loss) == WHEEL_ERR_DOMAIN);
    WHEEL_EXPECT(wheel_math_log_loss(zero_p.data(), zero_o.data(), 1UZ, 2UZ, 1e-15, &log_loss) == WHEEL_OK);

    // Closed-form Gaussian CRPS vs. tabulated CDF grid CRPS agreement.
    const double mean = 2.75;
    const double stddev = 0.20;
    const double obs = 2.90;
    double crps_exact = 0.0;
    WHEEL_EXPECT(wheel_math_crps_gaussian(mean, stddev, obs, &crps_exact) == WHEEL_OK);

    // At obs == mean, CRPS(N(mu, sigma^2), mu) = sigma * (2/sqrt(2*pi) - 1/sqrt(pi)) = sigma * (sqrt(2) - 1) / sqrt(pi).
    double crps_at_mean = 0.0;
    WHEEL_EXPECT(wheel_math_crps_gaussian(mean, stddev, mean, &crps_at_mean) == WHEEL_OK);
    const double expected_at_mean = stddev * (std::sqrt(2.0) - 1.0) / std::sqrt(3.14159265358979323846);
    WHEEL_EXPECT_NEAR(crps_at_mean, expected_at_mean, 1e-14);

    // Tabulate Gaussian CDF on [mean - 8*stddev, mean + 8*stddev] and compare against exact CRPS.
    const std::size_t grid_n = 2001UZ;
    std::vector<double> grid_z(grid_n);
    std::vector<double> grid_cdf(grid_n);
    const boost::math::normal_distribution<double> dist(mean, stddev);
    const double z_min = mean - 8.0 * stddev;
    const double z_max = mean + 8.0 * stddev;
    for (std::size_t k = 0UZ; k < grid_n; ++k) {
        const double x = z_min + (z_max - z_min) * (static_cast<double>(k) / static_cast<double>(grid_n - 1UZ));
        grid_z[k] = x;
        grid_cdf[k] = boost::math::cdf(dist, x);
    }

    double crps_grid = 0.0;
    WHEEL_EXPECT(wheel_math_crps_from_cdf_grid(grid_z.data(), grid_cdf.data(), grid_n, obs, &crps_grid) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(crps_grid, crps_exact, 1e-6);
}

} // namespace

int main() {
    test_luce_and_subset_conditioning();
    test_softmax_lse_stability();
    test_alr_and_ilr_bijections();
    test_fair_odds_bijections();
    test_scoring_rules();

    if (g_failures > 0) {
        std::fprintf(stderr, "wheel_math_coherence_tests: %d failure(s)\n", g_failures);
        return 1;
    }

    std::printf("wheel_math_coherence_tests: all Slice 1 tests passed.\n");
    return 0;
}
