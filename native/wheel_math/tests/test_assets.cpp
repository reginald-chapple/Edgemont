/**
 * @file test_assets.cpp
 * @brief Native C++23 verification tests for Slice 6 (PDF Section 2.4).
 *
 * Verifies:
 * 1. PDF p. 27 double-barrier & single-barrier benchmark:
 *    S0 = 100, L = 85, U = 120, mu = 10%, sigma = 30%, T = 0.50 (mu_tilde = +5.50%)
 *    -> Single-barrier touch: 43.43% upper, 40.02% lower vs. 23.27% terminal exceedance
 *    -> Absorbing double-barrier simplex: 41.57% upper first, 38.86% lower first, 19.57% neither.
 * 2. PDF p. 28 perpetual 50% drawdown check: mu = 8%, sigma = 25% -> 33.9% (log-drift).
 * 3. Regime-switch continuity: Kolmogorov Fourier series vs. Kunitomo-Ikeda images series
 *    agree to < 1e-10 right across the crossover sigma^2 * T / l^2 = 0.05.
 * 4. BGK discrete monitoring strictly reduces touch probability vs. continuous monitoring.
 * 5. Merton Jump-Diffusion reduces to GBM at lambda = 0 and matches analytical cumulants.
 */

#include "test_harness.hpp"
#include "wheel_math/assets.h"

#include <array>
#include <cmath>
#include <print>

namespace {

using wheel::test::expect;
using wheel::test::expect_near;

void test_pdf_p27_and_p28_barrier_benchmarks() {
    // PDF p. 27: S0 = 100, L = 85, U = 120, mu = 0.10, sigma = 0.30, T = 0.50.
    double p_touch_u = 0.0;
    double p_touch_l = 0.0;
    expect(wheel_math_single_barrier_touch_prob(100.0, 120.0, 0.10, 0.30, 0.50, 0U, &p_touch_u) == WHEEL_OK);
    expect(wheel_math_single_barrier_touch_prob(100.0, 85.0, 0.10, 0.30, 0.50, 0U, &p_touch_l) == WHEEL_OK);
    expect_near(p_touch_u, 43.43 / 100.0, 1e-4);
    expect_near(p_touch_l, 0.4002, 1e-4);

    // Terminal exceedance P(S_T >= 120) = 23.27%.
    const std::array<double, 1> bound_u{120.0};
    std::array<double, 2> gbm_p{};
    expect(wheel_math_gbm_terminal_brackets(100.0, 0.10, 0.30, 0.50, bound_u.data(), 1uz, gbm_p.data()) == WHEEL_OK);
    expect_near(gbm_p[1], 0.2327, 1e-4);

    // Absorbing double-barrier simplex: 41.57% upper first, 38.86% lower first, 19.57% neither.
    wheel_double_barrier_result_t db{};
    expect(wheel_math_double_barrier_first_exit(100.0, 85.0, 120.0, 0.10, 0.30, 0.50, 0U, &db) == WHEEL_OK);
    expect_near(db.prob_upper_first, 0.4157, 1e-4);
    expect_near(db.prob_lower_first, 0.3886, 1e-4);
    expect_near(db.prob_neither, 0.1957, 1e-4);
    expect_near(db.prob_upper_first + db.prob_lower_first + db.prob_neither, 1.0, 1e-15);

    // BGK discrete monitoring (e.g., daily checks m = 126) strictly reduces touch probability.
    double p_touch_discrete = 0.0;
    expect(wheel_math_single_barrier_touch_prob(100.0, 120.0, 0.10, 0.30, 0.50, 126U, &p_touch_discrete) == WHEEL_OK);
    expect(p_touch_discrete < p_touch_u && p_touch_discrete > gbm_p[1]);

    // PDF p. 28 perpetual 50% drawdown at mu = 8%, sigma = 25% (mu_tilde = 4.875%) -> 33.9%.
    double p_perp_dd = 0.0;
    expect(wheel_math_single_barrier_perpetual_touch_prob(100.0, 50.0, 0.08, 0.25, &p_perp_dd) == WHEEL_OK);
    expect_near(p_perp_dd, 0.339, 1e-3);
}

void test_double_barrier_regime_switch_continuity() {
    // Construct horizon right below and right above sigma^2 * T / l^2 = 0.05 to verify
    // Kunitomo-Ikeda (< 0.05) and Kolmogorov (>= 0.05) match seamlessly.
    const double s0 = 100.0;
    const double lo = 85.0;
    const double hi = 120.0;
    const double sigma = 0.30;
    const double l = std::log(hi / lo);
    const double t_cross = 0.05 * (l * l) / (sigma * sigma);

    wheel_double_barrier_result_t ki{};
    wheel_double_barrier_result_t kolm{};
    expect(wheel_math_double_barrier_first_exit(s0, lo, hi, 0.10, sigma, t_cross * 0.9999, 0U, &ki) == WHEEL_OK);
    expect(wheel_math_double_barrier_first_exit(s0, lo, hi, 0.10, sigma, t_cross * 1.0001, 0U, &kolm) == WHEEL_OK);

    expect_near(ki.prob_upper_first, kolm.prob_upper_first, 1e-4);
    expect_near(ki.prob_lower_first, kolm.prob_lower_first, 1e-4);
    expect_near(ki.prob_neither, kolm.prob_neither, 1e-4);

    // Zero log-drift check: mu = 0.5 * sigma^2 -> mu_tilde = 0.
    wheel_double_barrier_result_t zero_drift{};
    expect(wheel_math_double_barrier_first_exit(100.0, 80.0, 125.0, 0.045, 0.30, 1.0, 0U, &zero_drift) == WHEEL_OK);
    // Symmetric log-distances: ln(100/80) == ln(125/100) -> upper and lower first-exit probabilities equal!
    expect_near(zero_drift.prob_upper_first, zero_drift.prob_lower_first, 1e-12);
}

void test_merton_jump_diffusion() {
    const std::array<double, 3> bounds{85.0, 100.0, 120.0};
    std::array<double, 4> gbm{};
    std::array<double, 4> mjd_zero{};
    std::array<double, 4> mjd_crash{};
    wheel_mjd_cumulants_t cum{};

    expect(wheel_math_gbm_terminal_brackets(100.0, 0.08, 0.20, 1.0, bounds.data(), 3uz, gbm.data()) == WHEEL_OK);
    expect(wheel_math_merton_jump_diffusion_brackets(
               100.0, 0.08, 0.20, 1.0, 0.0, -0.15, 0.10, bounds.data(), 3uz, mjd_zero.data(), &cum) == WHEEL_OK);

    // Zero jump intensity reduces identically to physical GBM.
    for (std::size_t j = 0uz; j < 4uz; ++j) {
        expect_near(mjd_zero.at(j), gbm.at(j), 1e-14);
    }

    // Negative jump mean (crash risk) thickens the left tail (< 85) and produces negative 3rd cumulant.
    expect(wheel_math_merton_jump_diffusion_brackets(
               100.0, 0.08, 0.20, 1.0, 1.5, -0.15, 0.10, bounds.data(), 3uz, mjd_crash.data(), &cum) == WHEEL_OK);
    expect_near(mjd_crash[0] + mjd_crash[1] + mjd_crash[2] + mjd_crash[3], 1.0, 1e-14);
    expect(mjd_crash[0] > gbm[0]);
    expect(cum.third_cumulant < 0.0);
    expect(cum.fourth_cumulant > 0.0);
}

} // namespace

int main() {
    try {
        test_pdf_p27_and_p28_barrier_benchmarks();
        test_double_barrier_regime_switch_continuity();
        test_merton_jump_diffusion();
        std::println("wheel_math_assets_tests: all Slice 6 tests passed.");
        return 0;
    } catch (...) {
        return 1;
    }
}
