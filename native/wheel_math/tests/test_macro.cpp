/**
 * @file test_macro.cpp
 * @brief Native C++23 verification tests for Slice 5 (PDF Sections 2.3 & 3.2).
 *
 * Verifies:
 * 1. PDF Section 3.2 worked 4-way FOMC Ordered Probit benchmark:
 *    eta = -0.60, tau = (-1.80, -0.40, +1.10) -> (0.115070, 0.464190, 0.376175, 0.044565),
 *    fair decimal odds (8.690, 2.154, 2.658, 22.439).
 * 2. PDF p. 22 Headline CPI YoY benchmark (mu = 2.75%, s = 0.20%, bounds 2.40/2.70/3.00%):
 *    Student-t (nu = 5): 7.03% / 33.60% / 46.04% / 13.33%
 *    Gaussian:           4.01% / 36.12% / 49.31% / 10.56%
 * 3. Ordered Logit, Hamilton-Jorda two-stage Marked Point Process, Skew-Normal moment matching,
 *    and Skewed-t convergence to Student-t (alpha = 0) and Skew-Normal (large nu).
 */

#include "wheel_math/coherence.h"
#include "wheel_math/macro.h"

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

void test_pdf_section_3_2_fomc_ordered_probit() {
    // PDF Section 3.2: beta = (1.50, -1.25, 0.80), x = (0.20, 0.40, -0.50) -> eta = -0.60.
    const double eta = 1.50 * 0.20 + (-1.25) * 0.40 + 0.80 * (-0.50);
    WHEEL_EXPECT_NEAR(eta, -0.60, 1e-15);

    const std::array<double, 3> tau{-1.80, -0.40, 1.10};
    std::array<double, 4> p{};
    WHEEL_EXPECT(wheel_math_ordered_probit(eta, 1.0, tau.data(), 3UZ, p.data()) == WHEEL_OK);

    WHEEL_EXPECT_NEAR(p[0], 0.115070, 1e-6);
    WHEEL_EXPECT_NEAR(p[1], 0.464190, 1e-6);
    WHEEL_EXPECT_NEAR(p[2], 0.376175, 1e-6);
    WHEEL_EXPECT_NEAR(p[3], 0.044565, 1e-6);
    WHEEL_EXPECT_NEAR(p[0] + p[1] + p[2] + p[3], 1.0, 1e-15);

    // Fair decimal odds from PDF p. 38 table.
    std::array<wheel_fair_odds_t, 4> odds{};
    WHEEL_EXPECT(wheel_math_simplex_to_odds(p.data(), 4UZ, 1e-6, odds.data(), nullptr, nullptr) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(odds[0].decimal_odds, 8.690, 1e-3);
    WHEEL_EXPECT_NEAR(odds[1].decimal_odds, 2.154, 1e-3);
    WHEEL_EXPECT_NEAR(odds[2].decimal_odds, 2.658, 1e-3);
    WHEEL_EXPECT_NEAR(odds[3].decimal_odds, 22.439, 1e-3);

    // Unsorted cutpoints must be rejected.
    const std::array<double, 2> bad_tau{0.5, -0.5};
    std::array<double, 3> out3{};
    WHEEL_EXPECT(wheel_math_ordered_probit(0.0, 1.0, bad_tau.data(), 2UZ, out3.data()) == WHEEL_ERR_INVALID_ARGUMENT);
}

void test_pdf_p22_cpi_student_t_vs_gaussian() {
    // PDF p. 22: mu = 2.75%, scale s = 0.20%, brackets (2.40%, 2.70%, 3.00%).
    const std::array<double, 3> bounds{2.40, 2.70, 3.00};
    std::array<double, 4> p_norm{};
    std::array<double, 4> p_t5{};

    WHEEL_EXPECT(wheel_math_gaussian_brackets(2.75, 0.20, bounds.data(), 3UZ, 0.0, p_norm.data()) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_student_t_brackets(2.75, 0.20, 5.0, bounds.data(), 3UZ, 0.0, p_t5.data()) == WHEEL_OK);

    // Gaussian benchmark (PDF p. 22): 4.01% / 36.12% / 49.31% / 10.56%.
    WHEEL_EXPECT_NEAR(p_norm[0], 0.0401, 1e-4);
    WHEEL_EXPECT_NEAR(p_norm[1], 0.3612, 1e-4);
    WHEEL_EXPECT_NEAR(p_norm[2], 0.4931, 1e-4);
    WHEEL_EXPECT_NEAR(p_norm[3], 0.1056, 1e-4);

    // Student-t (nu = 5) benchmark (PDF p. 22): 7.03% / 33.60% / 46.04% / 13.33%.
    WHEEL_EXPECT_NEAR(p_t5[0], 0.0703, 1e-4);
    WHEEL_EXPECT_NEAR(p_t5[1], 0.3360, 1e-4);
    WHEEL_EXPECT_NEAR(p_t5[2], 0.4604, 1e-4);
    WHEEL_EXPECT_NEAR(p_t5[3], 0.1333, 1e-4);
}

void test_ordered_logit_mpp_skew_normal_and_skewed_t() {
    // Ordered Logit & Hamilton-Jorda MPP coherence.
    const std::array<double, 2> cuts{-1.0, 1.0};
    std::array<double, 3> logit_p{};
    WHEEL_EXPECT(wheel_math_ordered_logit(0.0, 1.0, cuts.data(), 2UZ, logit_p.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(logit_p[0], logit_p[2], 1e-15);
    WHEEL_EXPECT_NEAR(logit_p[0] + logit_p[1] + logit_p[2], 1.0, 1e-15);

    std::array<double, 4> mpp_p{};
    WHEEL_EXPECT(wheel_math_hamilton_jorda_mpp(0.35, -0.5, 1.0, cuts.data(), 2UZ, 2UZ, mpp_p.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(mpp_p[2], 0.65, 1e-15);
    WHEEL_EXPECT_NEAR(mpp_p[0] + mpp_p[1] + mpp_p[2] + mpp_p[3], 1.0, 1e-15);

    // Skew-Normal moment matching at alpha = 0 returns exact (mu, sigma).
    double xi = 0.0;
    double omega = 0.0;
    WHEEL_EXPECT(wheel_math_skew_normal_moment_match(2.75, 0.20, 0.0, &xi, &omega) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(xi, 2.75, 1e-15);
    WHEEL_EXPECT_NEAR(omega, 0.20, 1e-15);

    // Skew-Normal with negative slant shifts xi above target_mean and omega above target_stddev.
    WHEEL_EXPECT(wheel_math_skew_normal_moment_match(2.0, 1.0, -3.0, &xi, &omega) == WHEEL_OK);
    WHEEL_EXPECT(xi > 2.0 && omega > 1.0);

    // Skewed-t with alpha = 0 matches Student-t identically, and with large nu approaches Skew-Normal.
    double cdf_st_sym = 0.0;
    WHEEL_EXPECT(wheel_math_skewed_t_cdf(2.40, 2.75, 0.20, 0.0, 5.0, &cdf_st_sym) == WHEEL_OK);
    const std::array<double, 1> single_b{2.40};
    std::array<double, 2> st_b{};
    WHEEL_EXPECT(wheel_math_student_t_brackets(2.75, 0.20, 5.0, single_b.data(), 1UZ, 0.0, st_b.data()) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(cdf_st_sym, st_b[0], 1e-12);

    double cdf_sn = 0.0;
    double cdf_st_large_nu = 0.0;
    WHEEL_EXPECT(wheel_math_skew_normal_cdf(-0.5, 0.0, 1.0, -2.5, &cdf_sn) == WHEEL_OK);
    WHEEL_EXPECT(wheel_math_skewed_t_cdf(-0.5, 0.0, 1.0, -2.5, 500.0, &cdf_st_large_nu) == WHEEL_OK);
    WHEEL_EXPECT_NEAR(cdf_st_large_nu, cdf_sn, 1e-3);

    // Skewed-t brackets sum to 1.0.
    const std::array<double, 3> gdp_bounds{-1.0, 1.0, 3.0};
    std::array<double, 4> gdp_p{};
    WHEEL_EXPECT(wheel_math_skewed_t_brackets(2.0, 1.2, -3.0, 5.0, gdp_bounds.data(), 3UZ, 0.0, gdp_p.data()) ==
                 WHEEL_OK);
    WHEEL_EXPECT_NEAR(gdp_p[0] + gdp_p[1] + gdp_p[2] + gdp_p[3], 1.0, 1e-14);
}

} // namespace

int main() {
    test_pdf_section_3_2_fomc_ordered_probit();
    test_pdf_p22_cpi_student_t_vs_gaussian();
    test_ordered_logit_mpp_skew_normal_and_skewed_t();

    if (g_failures > 0) {
        std::fprintf(stderr, "wheel_math_macro_tests: %d failure(s)\n", g_failures);
        return 1;
    }

    std::printf("wheel_math_macro_tests: all Slice 5 tests passed.\n");
    return 0;
}
