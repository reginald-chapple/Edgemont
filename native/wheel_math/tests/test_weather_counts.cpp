/**
 * @file test_weather_counts.cpp
 * @brief Native C++23 verification tests for Slice 7 (PDF Section 2.5).
 *
 * Verifies:
 * 1. Gaussian EMOS with +/-0.5 deg integer-rounding bounds (86-87F bracket spans 85.5-87.5F)
 *    and BMA normal mixture coherence.
 * 2. ZIG & CSG precipitation CDFs (dry-day mass at y = 0, zero for y < 0) and GEV continuity
 *    across xi -> 0 (Gumbel limit) + Frechet/Reversed Weibull support clamping.
 * 3. Poisson, Negative Binomial, and CMP count brackets: CMP matches Poisson at eta = 1,
 *    matches Geometric(1 - theta) at eta = 0 (theta < 1), and rejects divergent (eta=0, theta>=1).
 * 4. Weibull conditional completion and K-way Competing-Risks CIF:
 *    - Matches closed-form Exponential formula when k_j == 1.
 *    - Handles decaying hazards (k_j < 1) without endpoint singularity.
 *    - Satisfies sum(CIF_j) + p_none == 1.0 and strictly stays below naive marginal complements.
 */

#include "wheel_math/weather_counts.h"

#include <array>
#include <cmath>
#include <cstdint>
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

void test_weather_emos_bma_precip_and_gev() {
    // EMOS temperature brackets: ensemble centered at 86.5F -> 86-87F bracket (85.5 to 87.5F)
    // is symmetric around the mean!
    const std::array<double, 4> ens{85.0, 86.0, 87.0, 88.0};
    const std::array<std::int32_t, 2> uppers{85, 87}; // (<=85), (86-87), (>=88)
    std::array<double, 3> probs{};
    double mu_e = 0.0;
    double sd_e = 0.0;
    WHEEL_EXPECT(wheel_math_emos_temperature_brackets(
                     ens.data(), nullptr, 4UZ, 0.0, 1.0, 1.0, uppers.data(), 2UZ, probs.data(), &mu_e, &sd_e) ==
                 WHEEL_OK);
    WHEEL_EXPECT_NEAR(mu_e, 86.5, 1e-12);
    WHEEL_EXPECT_NEAR(probs[0], probs[2], 1e-12);
    WHEEL_EXPECT_NEAR(probs[0] + probs[1] + probs[2], 1.0, 1e-15);

    // BMA normal mixture coherence.
    const std::array<double, 2> means{70.0, 78.0};
    const std::array<double, 2> weights{0.6, 0.4};
    const std::array<double, 2> bma_bounds{72.0, 76.0};
    std::array<double, 3> bma_p{};
    WHEEL_EXPECT(wheel_math_bma_normal_mixture_brackets(
                     means.data(), weights.data(), 2UZ, 2.0, bma_bounds.data(), 2UZ, 0.0, bma_p.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(bma_p[0] + bma_p[1] + bma_p[2], 1.0, 1e-15);

    // ZIG & CSG precipitation CDFs.
    double zig0 = 0.0;
    double zig_neg = 0.0;
    double zig_pos = 0.0;
    WHEEL_EXPECT(wheel_math_zig_cdf(-0.1, 0.65, 2.0, 0.5, &zig_neg) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_zig_cdf(0.0, 0.65, 2.0, 0.5, &zig0) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_zig_cdf(1.0, 0.65, 2.0, 0.5, &zig_pos) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(zig_neg, 0.0, 1e-15);
    WHEEL_EXPECT_NEAR(zig0, 0.65, 1e-15);
    WHEEL_EXPECT(zig_pos > 0.65 && zig_pos < 1.0);

    double csg0 = 0.0;
    double csg_pos = 0.0;
    WHEEL_EXPECT(wheel_math_csg_cdf(0.0, 2.0, 1.0, 0.5, &csg0) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_csg_cdf(1.5, 2.0, 1.0, 0.5, &csg_pos) == WHEEL_OK);
    WHEEL_EXPECT(csg0 > 0.0 && csg_pos > csg0 && csg_pos < 1.0);

    // GEV continuity across xi -> 0 (Gumbel limit).
    double gev_zero = 0.0;
    double gev_eps = 0.0;
    WHEEL_EXPECT(wheel_math_gev_cdf(102.0, 100.0, 5.0, 0.0, &gev_zero) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_gev_cdf(102.0, 100.0, 5.0, 1e-9, &gev_eps) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(gev_zero, gev_eps, 1e-8);

    // Reversed Weibull (xi = -0.5) upper bound is mu - sigma/xi = 100 + 10 = 110 -> CDF == 1.0 at y >= 110.
    double gev_rw = 0.0;
    WHEEL_EXPECT(wheel_math_gev_cdf(110.0, 100.0, 5.0, -0.5, &gev_rw) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(gev_rw, 1.0, 1e-15);
}

void test_discrete_count_brackets() {
    const std::array<std::uint32_t, 3> uppers{5U, 10U, 15U};
    std::array<double, 4> p_pois{};
    std::array<double, 4> p_cmp_eta1{};
    std::array<double, 4> p_nb{};

    WHEEL_EXPECT(wheel_math_poisson_count_brackets(8.0, uppers.data(), 3UZ, p_pois.data()) == WHEEL_OK);
    double log_z = 0.0;
    WHEEL_EXPECT(wheel_math_cmp_count_brackets(8.0, 1.0, uppers.data(), 3UZ, p_cmp_eta1.data(), &log_z) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(log_z, 8.0, 1e-12); // For Poisson (eta=1), Z(lambda, 1) = exp(lambda) -> ln Z = lambda.
    for (std::size_t j = 0UZ; j < 4UZ; ++j) {
        WHEEL_EXPECT_NEAR(p_cmp_eta1[j], p_pois[j], 1e-12);
    }

    // CMP with eta = 0, theta = 0.6 is Geometric(p = 0.4): P(N <= 0) = 0.4, P(N = 1) = 0.24.
    const std::array<std::uint32_t, 2> geom_uppers{0U, 1U};
    std::array<double, 3> p_geom{};
    WHEEL_EXPECT(wheel_math_cmp_count_brackets(0.6, 0.0, geom_uppers.data(), 2UZ, p_geom.data(), nullptr) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_geom[0], 0.4, 1e-12);
    WHEEL_EXPECT_NEAR(p_geom[1], 0.24, 1e-12);
    WHEEL_EXPECT_NEAR(p_geom[2], 0.36, 1e-12);

    // Divergent CMP (eta = 0, theta >= 1) must be rejected.
    WHEEL_EXPECT(wheel_math_cmp_count_brackets(1.0, 0.0, geom_uppers.data(), 2UZ, p_geom.data(), nullptr) ==
                 WHEEL_ERR_DOMAIN);

    // Negative Binomial overdispersion widens tail brackets relative to Poisson of equal mean.
    WHEEL_EXPECT(wheel_math_negbin_count_brackets(8.0, 4.0, uppers.data(), 3UZ, p_nb.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_nb[0] + p_nb[1] + p_nb[2] + p_nb[3], 1.0, 1e-15);
    WHEEL_EXPECT(p_nb[0] > p_pois[0] && p_nb[3] > p_pois[3]);
}

void test_weibull_and_competing_risks_cif() {
    // Exponential (k = 1) memoryless property: P(T_ev <= 2 | T_ev > 1) == P(T_ev <= 1 | T_ev > 0).
    double p_cond = 0.0;
    double p_fresh = 0.0;
    WHEEL_EXPECT(wheel_math_weibull_conditional_completion(4.0, 1.0, 1.0, 2.0, &p_cond) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_weibull_conditional_completion(4.0, 1.0, 0.0, 1.0, &p_fresh) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(p_cond, p_fresh, 1e-15);

    // Competing-risks CIF: Exponential closed-form vs. nearly-Exponential quadrature (k = 1 + 1e-6) agreement.
    const std::array<double, 2> scales{2.0, 3.0};
    const std::array<double, 2> k_exp{1.0, 1.0};
    const std::array<double, 2> k_near_exp{1.000001, 1.000001};
    std::array<double, 3> cif_exp{};
    std::array<double, 3> cif_quad{};

    WHEEL_EXPECT(wheel_math_competing_risks_cif(scales.data(), k_exp.data(), 2UZ, 1.5, cif_exp.data()) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_competing_risks_cif(scales.data(), k_near_exp.data(), 2UZ, 1.5, cif_quad.data()) ==
                 WHEEL_OK);
    for (std::size_t j = 0UZ; j < 3UZ; ++j) {
        WHEEL_EXPECT_NEAR(cif_exp[j], cif_quad[j], 1e-5);
    }

    // Decaying hazard (k < 1) competing risks: verify simplex coherence & strictly less than naive marginal complements.
    const std::array<double, 2> k_decay{0.6, 1.4};
    std::array<double, 3> cif_mixed{};
    WHEEL_EXPECT(wheel_math_competing_risks_cif(scales.data(), k_decay.data(), 2UZ, 2.0, cif_mixed.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(cif_mixed[0] + cif_mixed[1] + cif_mixed[2], 1.0, 1e-14);

    const double naive_marginal_0 = 1.0 - std::exp(-std::pow(2.0 / scales[0], k_decay[0]));
    const double naive_marginal_1 = 1.0 - std::exp(-std::pow(2.0 / scales[1], k_decay[1]));
    WHEEL_EXPECT(cif_mixed[0] < naive_marginal_0);
    WHEEL_EXPECT(cif_mixed[1] < naive_marginal_1);
}

} // namespace

int main() {
    test_weather_emos_bma_precip_and_gev();
    test_discrete_count_brackets();
    test_weibull_and_competing_risks_cif();

    if (g_failures > 0) {
        std::fprintf(stderr, "wheel_math_weather_counts_tests: %d failure(s)\n", g_failures);
        return 1;
    }

    std::printf("wheel_math_weather_counts_tests: all Slice 7 tests passed.\n");
    return 0;
}
