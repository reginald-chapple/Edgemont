/**
 * @file sports_scores.cpp
 * @brief Implementation of PDF Section 2.1 Part 2 discrete score-distribution models:
 *        Dixon-Coles, Bivariate Poisson, DIBP, Skellam, and Negative Binomial convolution.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/sports_scores.h"
#include "wheel_math/validation.hpp"

#include <boost/math/special_functions/bessel.hpp>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <utility>
#include <vector>

namespace wheel::math::detail {

static_assert(std::is_standard_layout_v<wheel_three_way_result_t>,
              "wheel_three_way_result_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_three_way_result_t>,
              "wheel_three_way_result_t must be trivially copyable for C ABI interop");

namespace {

inline constexpr std::size_t kMaxDiscreteSupport = 100'000UZ;
inline constexpr double kTailStopTolerance = 1e-14;

/**
 * @brief Log-PMF of Poisson(lambda) at integer count k >= 0.
 */
[[nodiscard]] double log_poisson_pmf(double lambda, std::uint32_t k) noexcept {
    if (lambda == 0.0) {
        return (k == 0U) ? 0.0 : -std::numeric_limits<double>::infinity();
    }
    const auto kd = static_cast<double>(k);
    return -lambda + kd * std::log(lambda) - ln_gamma_positive(kd + 1.0);
}

/**
 * @brief Log-PMF of Negative Binomial(mean = mu, dispersion = r) at integer count k >= 0.
 */
[[nodiscard]] double log_negbin_pmf(double mu, double r, std::uint32_t k) noexcept {
    const auto kd = static_cast<double>(k);
    const double r_plus_mu = r + mu;
    return ln_gamma_positive(kd + r) - ln_gamma_positive(kd + 1.0) - ln_gamma_positive(r) +
           r * std::log(r / r_plus_mu) + kd * std::log(mu / r_plus_mu);
}

/**
 * @brief Validates Dixon-Coles feasibility bounds for rho (PDF Section 2.1, p. 14).
 */
[[nodiscard]] bool is_valid_dixon_coles_rho(double lambda, double mu, double rho) noexcept {
    if (!is_finite(rho)) {
        return false;
    }
    const double lower = std::max(-1.0 / lambda, -1.0 / mu);
    const double upper = std::min(1.0, 1.0 / (lambda * mu));
    return rho >= lower - 1e-15 && rho <= upper + 1e-15;
}

/**
 * @brief Dixon-Coles low-score dependence multiplier tau_{lambda, mu}(x, y) (PDF p. 11).
 */
[[nodiscard]] double dixon_coles_tau(double lambda, double mu, double rho, std::uint32_t x, std::uint32_t y) noexcept {
    if (x == 0U && y == 0U) {
        return 1.0 - lambda * mu * rho;
    }
    if (x == 0U && y == 1U) {
        return 1.0 + lambda * rho;
    }
    if (x == 1U && y == 0U) {
        return 1.0 + mu * rho;
    }
    if (x == 1U && y == 1U) {
        return 1.0 - rho;
    }
    return 1.0;
}

/**
 * @brief Evaluates Skellam(lambda1, lambda2) PMF at integer k using Boost.Math cyl_bessel_i.
 *
 * When 2*sqrt(lambda1*lambda2) <= 500, direct Bessel evaluation is overflow-free.
 * For very large scoring rates where cyl_bessel_i would overflow double, falls back
 * to exact log-space Poisson convolution over the significant support around the mode.
 */
[[nodiscard]] wheel_status_t eval_skellam_pmf(double lambda1, double lambda2, std::int32_t k, double& out_prob) {
    const double z = 2.0 * std::sqrt(lambda1 * lambda2);
    const std::int64_t abs_k_i64 = (k >= 0) ? static_cast<std::int64_t>(k) : -static_cast<std::int64_t>(k);

    if (z <= 500.0 && abs_k_i64 <= 10'000) {
        const double bessel = boost::math::cyl_bessel_i(static_cast<double>(abs_k_i64), z);
        if (std::isfinite(bessel)) {
            const double log_prefactor = -(lambda1 + lambda2) + 0.5 * static_cast<double>(k) * std::log(lambda1 / lambda2);
            const double val = std::exp(log_prefactor) * bessel;
            if (std::isfinite(val)) {
                out_prob = (val < 0.0) ? 0.0 : val;
                return WHEEL_OK;
            }
        }
    }

    // Overflow-safe fallback: sum_y P_Pois(y + k; lambda1) * P_Pois(y; lambda2) around the mode.
    const std::int64_t y_min = std::max<std::int64_t>(0, -static_cast<std::int64_t>(k));
    const double y_center = std::max(static_cast<double>(y_min), lambda2);
    const double spread = 12.0 * std::sqrt(lambda1 + lambda2) + 25.0;
    const std::int64_t lo = std::max<std::int64_t>(y_min, static_cast<std::int64_t>(std::floor(y_center - spread)));
    const auto hi = static_cast<std::int64_t>(std::ceil(y_center + spread));

    double sum = 0.0;
    for (std::int64_t y = lo; y <= hi; ++y) {
        const std::int64_t x = y + static_cast<std::int64_t>(k);
        if (!std::in_range<std::uint32_t>(x) || !std::in_range<std::uint32_t>(y)) {
            continue;
        }
        const double lp = log_poisson_pmf(lambda1, static_cast<std::uint32_t>(x)) +
                          log_poisson_pmf(lambda2, static_cast<std::uint32_t>(y));
        sum += std::exp(lp);
    }

    if (!std::isfinite(sum)) {
        return WHEEL_ERR_NUMERICAL_OVERFLOW;
    }
    out_prob = sum;
    return WHEEL_OK;
}

/**
 * @brief Builds contiguous Negative Binomial PMF vector until cumulative mass >= 1 - kTailStopTolerance.
 */
[[nodiscard]] wheel_status_t build_negbin_pmf_table(double mu, double r, std::vector<double>& out_pmf) {
    out_pmf.clear();
    const double variance = mu + (mu * mu) / r;
    const std::size_t initial_cap = std::min<std::size_t>(
        kMaxDiscreteSupport,
        static_cast<std::size_t>(std::ceil(mu + 10.0 * std::sqrt(variance) + 32.0)));
    out_pmf.reserve(initial_cap);

    double cdf = 0.0;
    const double mode_est = mu;
    for (std::uint32_t k = 0U; k < static_cast<std::uint32_t>(kMaxDiscreteSupport); ++k) {
        const double p = std::exp(log_negbin_pmf(mu, r, k));
        if (!std::isfinite(p)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }
        out_pmf.push_back(p);
        cdf += p;
        if (static_cast<double>(k) > mode_est && (1.0 - cdf) < kTailStopTolerance && p < kTailStopTolerance) {
            return WHEEL_OK;
        }
    }

    // Accept if we captured essentially all mass; otherwise signal non-convergence.
    return (cdf > 1.0 - 1e-9) ? WHEEL_OK : WHEEL_ERR_NON_CONVERGENT;
}

} // namespace

} // namespace wheel::math::detail

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dixon_coles_pmf(
    double lambda_home,
    double mu_away,
    double rho,
    uint32_t home_goals,
    uint32_t away_goals,
    double* out_prob) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(lambda_home) || !is_positive_finite(mu_away)) {
            return WHEEL_ERR_DOMAIN;
        }
        if (!is_valid_dixon_coles_rho(lambda_home, mu_away, rho)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double base = std::exp(log_poisson_pmf(lambda_home, home_goals) +
                                     log_poisson_pmf(mu_away, away_goals));
        const double tau = dixon_coles_tau(lambda_home, mu_away, rho, home_goals, away_goals);
        const double prob = base * std::max(0.0, tau);
        *out_prob = prob;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dixon_coles_match_probs(
    double lambda_home,
    double mu_away,
    double rho,
    wheel_three_way_result_t* out_result) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(lambda_home) || !is_positive_finite(mu_away)) {
            return WHEEL_ERR_DOMAIN;
        }
        if (!is_valid_dixon_coles_rho(lambda_home, mu_away, rho)) {
            return WHEEL_ERR_DOMAIN;
        }

        wheel_three_way_result_t base{};
        const wheel_status_t st = wheel_math_skellam_match_probs(lambda_home, mu_away, &base);
        if (st != WHEEL_OK) {
            return st;
        }

        // Exact analytical 4-cell Dixon-Coles adjustment:
        //   (0,0): -lambda*mu*rho * e^-(lambda+mu)     [Draw]
        //   (1,1): -rho * lambda*mu * e^-(lambda+mu)   [Draw]
        //   (1,0): +mu*rho * lambda * e^-(lambda+mu)   [Home Win]
        //   (0,1): +lambda*rho * mu * e^-(lambda+mu)   [Away Win]
        const double delta = rho * lambda_home * mu_away * std::exp(-(lambda_home + mu_away));
        out_result->prob_home_win = std::clamp(base.prob_home_win + delta, 0.0, 1.0);
        out_result->prob_draw = std::clamp(base.prob_draw - 2.0 * delta, 0.0, 1.0);
        out_result->prob_away_win = std::clamp(base.prob_away_win + delta, 0.0, 1.0);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_bivariate_poisson_pmf(
    double lambda1,
    double lambda2,
    double lambda3,
    uint32_t home_goals,
    uint32_t away_goals,
    double* out_prob) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(lambda1) || !is_positive_finite(lambda2) || !is_non_negative_finite(lambda3)) {
            return WHEEL_ERR_DOMAIN;
        }

        if (lambda3 == 0.0) {
            *out_prob = std::exp(log_poisson_pmf(lambda1, home_goals) + log_poisson_pmf(lambda2, away_goals));
            return WHEEL_OK;
        }

        const std::uint32_t k_max = std::min(home_goals, away_goals);
        const double log_base = -(lambda1 + lambda2 + lambda3);
        const double log_l1 = std::log(lambda1);
        const double log_l2 = std::log(lambda2);
        const double log_l3 = std::log(lambda3);

        // Sum in log-space via max-shift:
        // term(k) = exp(-(l1+l2+l3)) * l1^(x-k)/(x-k)! * l2^(y-k)/(y-k)! * l3^k/k!
        std::vector<double> log_terms;
        log_terms.reserve(static_cast<std::size_t>(k_max) + 1UZ);
        double max_log = -std::numeric_limits<double>::infinity();

        for (std::uint32_t k = 0U; k <= k_max; ++k) {
            const auto x_minus_k = static_cast<double>(home_goals - k);
            const auto y_minus_k = static_cast<double>(away_goals - k);
            const auto kd = static_cast<double>(k);
            const double lt = log_base +
                              x_minus_k * log_l1 - ln_gamma_positive(x_minus_k + 1.0) +
                              y_minus_k * log_l2 - ln_gamma_positive(y_minus_k + 1.0) +
                              kd * log_l3 - ln_gamma_positive(kd + 1.0);
            log_terms.push_back(lt);
            if (lt > max_log) {
                max_log = lt;
            }
        }

        double sum = 0.0;
        for (const double lt : log_terms) {
            sum += std::exp(lt - max_log);
        }

        *out_prob = std::exp(max_log + std::log(sum));
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dibp_pmf(
    double lambda1,
    double lambda2,
    double lambda3,
    double inflation_weight,
    double diag_theta,
    uint32_t home_goals,
    uint32_t away_goals,
    double* out_prob) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_probability_closed(inflation_weight) || !is_non_negative_finite(diag_theta)) {
            return WHEEL_ERR_DOMAIN;
        }

        double bp_prob = 0.0;
        const wheel_status_t st =
            wheel_math_bivariate_poisson_pmf(lambda1, lambda2, lambda3, home_goals, away_goals, &bp_prob);
        if (st != WHEEL_OK) {
            return st;
        }

        double diag_prob = 0.0;
        if (home_goals == away_goals) {
            diag_prob = std::exp(log_poisson_pmf(diag_theta, home_goals));
        }

        *out_prob = (1.0 - inflation_weight) * bp_prob + inflation_weight * diag_prob;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skellam_pmf(
    double lambda1,
    double lambda2,
    int32_t margin_k,
    double* out_prob) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(lambda1) || !is_positive_finite(lambda2)) {
            return WHEEL_ERR_DOMAIN;
        }

        double prob = 0.0;
        const wheel_status_t st = eval_skellam_pmf(lambda1, lambda2, margin_k, prob);
        if (st != WHEEL_OK) {
            return st;
        }
        *out_prob = prob;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skellam_match_probs(
    double lambda1,
    double lambda2,
    wheel_three_way_result_t* out_result) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(lambda1) || !is_positive_finite(lambda2)) {
            return WHEEL_ERR_DOMAIN;
        }

        double p_draw = 0.0;
        wheel_status_t st = eval_skellam_pmf(lambda1, lambda2, 0, p_draw);
        if (st != WHEEL_OK) {
            return st;
        }

        const double mean_diff = lambda1 - lambda2;
        const double sd_diff = std::sqrt(lambda1 + lambda2);
        const auto min_k_win = static_cast<std::int32_t>(std::max(10.0, std::ceil(mean_diff + 8.0 * sd_diff)));
        const auto min_k_loss = static_cast<std::int32_t>(std::max(10.0, std::ceil(-mean_diff + 8.0 * sd_diff)));

        double p_win = 0.0;
        for (std::int32_t k = 1; std::cmp_less_equal(k, kMaxDiscreteSupport); ++k) {
            double pk = 0.0;
            st = eval_skellam_pmf(lambda1, lambda2, k, pk);
            if (st != WHEEL_OK) {
                return st;
            }
            p_win += pk;
            if (k >= min_k_win && pk < kTailStopTolerance) {
                break;
            }
        }

        double p_loss = 0.0;
        for (std::int32_t k = 1; std::cmp_less_equal(k, kMaxDiscreteSupport); ++k) {
            double pk = 0.0;
            st = eval_skellam_pmf(lambda1, lambda2, -k, pk);
            if (st != WHEEL_OK) {
                return st;
            }
            p_loss += pk;
            if (k >= min_k_loss && pk < kTailStopTolerance) {
                break;
            }
        }

        const double total = p_win + p_draw + p_loss;
        if (!is_positive_finite(total) || std::abs(total - 1.0) > 1e-7) {
            return WHEEL_ERR_NON_CONVERGENT;
        }

        // Normalize residual 1e-15 rounding so simplex sum is exact.
        out_result->prob_home_win = p_win / total;
        out_result->prob_draw = p_draw / total;
        out_result->prob_away_win = p_loss / total;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_pmf(
    double mean,
    double dispersion_r,
    uint32_t count_x,
    double* out_prob) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(mean) || !is_positive_finite(dispersion_r)) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_prob = std::exp(log_negbin_pmf(mean, dispersion_r, count_x));
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_margin_pmf(
    double mean_home,
    double r_home,
    double mean_away,
    double r_away,
    int32_t margin_k,
    double* out_prob) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(mean_home) || !is_positive_finite(r_home) ||
            !is_positive_finite(mean_away) || !is_positive_finite(r_away)) {
            return WHEEL_ERR_DOMAIN;
        }

        std::vector<double> px;
        std::vector<double> py;
        wheel_status_t st = build_negbin_pmf_table(mean_home, r_home, px);
        if (st != WHEEL_OK) {
            return st;
        }
        st = build_negbin_pmf_table(mean_away, r_away, py);
        if (st != WHEEL_OK) {
            return st;
        }

        double prob = 0.0;
        const auto k64 = static_cast<std::int64_t>(margin_k);
        const std::int64_t y_start = std::max<std::int64_t>(0, -k64);
        const std::int64_t y_end = std::min<std::int64_t>(
            static_cast<std::int64_t>(py.size()) - 1,
            static_cast<std::int64_t>(px.size()) - 1 - k64);

        for (std::int64_t y = y_start; y <= y_end; ++y) {
            prob += px[static_cast<std::size_t>(y + k64)] * py[static_cast<std::size_t>(y)];
        }

        *out_prob = prob;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_match_probs(
    double mean_home,
    double r_home,
    double mean_away,
    double r_away,
    wheel_three_way_result_t* out_result) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(mean_home) || !is_positive_finite(r_home) ||
            !is_positive_finite(mean_away) || !is_positive_finite(r_away)) {
            return WHEEL_ERR_DOMAIN;
        }

        std::vector<double> px;
        std::vector<double> py;
        wheel_status_t st = build_negbin_pmf_table(mean_home, r_home, px);
        if (st != WHEEL_OK) {
            return st;
        }
        st = build_negbin_pmf_table(mean_away, r_away, py);
        if (st != WHEEL_OK) {
            return st;
        }

        // O(K) prefix-sum convolution:
        //   P(X == Y) = sum_k px[k] * py[k]
        //   P(X > Y)  = sum_{x>=1} px[x] * F_Y(x - 1)
        //   P(X < Y)  = sum_{y>=1} py[y] * F_X(y - 1)
        const std::size_t common_len = std::min(px.size(), py.size());
        double p_draw = 0.0;
        for (std::size_t k = 0UZ; k < common_len; ++k) {
            p_draw += px[k] * py[k];
        }

        double p_win = 0.0;
        double cdf_y = 0.0;
        for (std::size_t x = 1UZ; x < px.size(); ++x) {
            if (x - 1UZ < py.size()) {
                cdf_y += py[x - 1UZ];
            }
            p_win += px[x] * cdf_y;
        }

        double p_loss = 0.0;
        double cdf_x = 0.0;
        for (std::size_t y = 1UZ; y < py.size(); ++y) {
            if (y - 1UZ < px.size()) {
                cdf_x += px[y - 1UZ];
            }
            p_loss += py[y] * cdf_x;
        }

        const double total = p_win + p_draw + p_loss;
        if (!is_positive_finite(total) || std::abs(total - 1.0) > 1e-7) {
            return WHEEL_ERR_NON_CONVERGENT;
        }

        out_result->prob_home_win = p_win / total;
        out_result->prob_draw = p_draw / total;
        out_result->prob_away_win = p_loss / total;
        return WHEEL_OK;
    });
}

} // extern "C"
