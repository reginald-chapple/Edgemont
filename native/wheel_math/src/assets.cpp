/**
 * @file assets.cpp
 * @brief Implementation of PDF Section 2.4 physical-measure GBM, Merton Jump-Diffusion,
 *        single-barrier Inverse Gaussian + BGK shift, and 3-way double-barrier first-exit models.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/assets.h"
#include "wheel_math/validation.hpp"

#include <boost/math/constants/constants.hpp>
#include <boost/math/distributions/normal.hpp>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace wheel::math::detail {

static_assert(std::is_standard_layout_v<wheel_mjd_cumulants_t>,
              "wheel_mjd_cumulants_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_mjd_cumulants_t>,
              "wheel_mjd_cumulants_t must be trivially copyable for C ABI interop");
static_assert(std::is_standard_layout_v<wheel_double_barrier_result_t>,
              "wheel_double_barrier_result_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_double_barrier_result_t>,
              "wheel_double_barrier_result_t must be trivially copyable for C ABI interop");

namespace {

// Broadie-Glasserman-Kou (1997) constant: beta = -zeta(1/2) / sqrt(2 * pi) (PDF p. 25 & p. 27).
inline constexpr double kBgkBeta = 0.5825971579390107;
inline constexpr double kRegimeSwitchThreshold = 0.05;
inline constexpr std::size_t kMaxSeriesTerms = 5000UZ;

/**
 * @brief Validates strictly positive, strictly increasing price boundaries.
 */
[[nodiscard]] bool is_strictly_increasing_positive(std::span<const double> bounds) noexcept {
    for (std::size_t i = 0UZ; i < bounds.size(); ++i) {
        if (!is_positive_finite(bounds[i])) {
            return false;
        }
        if (i > 0UZ && bounds[i] <= bounds[i - 1UZ]) {
            return false;
        }
    }
    return true;
}

/**
 * @brief Scaled complementary error function erfcx(x) = exp(x^2) * erfc(x) for x >= 0.
 *
 * Uses exact `exp(x^2) * erfc(x)` for moderate x <= 25 and the rapidly convergent
 * asymptotic continued fraction for x > 25 so `exp(x^2)` never overflows.
 */
[[nodiscard]] double erfcx_nonneg(double x) noexcept {
    if (x <= 25.0) {
        return std::exp(x * x) * std::erfc(x);
    }
    // Asymptotic expansion: erfcx(x) ~ (1 / (sqrt(pi) * x)) * (1 - 1/(2x^2) + 3/(4x^4) - 15/(8x^6) + ...)
    const double inv_sqrt_pi = boost::math::constants::one_div_root_pi<double>();
    const double inv_2x2 = 0.5 / (x * x);
    double term = 1.0;
    double sum = 1.0;
    for (int k = 1; k <= 8; ++k) {
        term *= -static_cast<double>(2 * k - 1) * inv_2x2;
        sum += term;
    }
    return (inv_sqrt_pi / x) * sum;
}

/**
 * @brief Evaluates exp(exponent) * Phi(z) without intermediate overflow when exponent is large and z < 0.
 *
 * Uses the identity: Phi(z) = 0.5 * exp(-z^2 / 2) * erfcx(-z / sqrt(2)) for z < 0,
 * so exp(exponent) * Phi(z) = 0.5 * exp(exponent - 0.5 * z^2) * erfcx(-z / sqrt(2)).
 */
[[nodiscard]] double exp_times_normal_cdf(double exponent, double z) noexcept {
    if (z < 0.0) {
        const double combined_exp = exponent - 0.5 * z * z;
        if (combined_exp < -745.0) {
            return 0.0;
        }
        const double inv_sqrt2 = boost::math::constants::one_div_root_two<double>();
        return 0.5 * std::exp(combined_exp) * erfcx_nonneg(-z * inv_sqrt2);
    }
    const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);
    return std::exp(exponent) * boost::math::cdf(standard_normal, z);
}

/**
 * @brief Evaluates single-barrier first-passage CDF psi(d, drift_signed) for distance d > 0:
 *        Phi((-d + drift_signed * T) / (sigma * sqrt(T)))
 *        + exp(2 * drift_signed * d / sigma^2) * Phi((-d - drift_signed * T) / (sigma * sqrt(T))).
 */
[[nodiscard]] double single_barrier_psi(double d, double drift_signed, double sigma, double horizon) noexcept {
    const double sqrt_t = std::sqrt(horizon);
    const double denom = sigma * sqrt_t;
    const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);
    const double term1 = boost::math::cdf(standard_normal, (-d + drift_signed * horizon) / denom);
    const double exp_arg = (2.0 * drift_signed * d) / (sigma * sigma);
    const double term2 = exp_times_normal_cdf(exp_arg, (-d - drift_signed * horizon) / denom);
    return std::clamp(term1 + term2, 0.0, 1.0);
}

/**
 * @brief Computes overflow-safe perpetual exit probability for upper barrier:
 *        exp(gamma * (l - x)) * sinh(gamma * x) / sinh(gamma * l).
 */
[[nodiscard]] double perpetual_upper_exit(double x, double l, double gamma) noexcept {
    const double gl = gamma * l;
    if (std::abs(gl) < 1e-8) {
        return x / l;
    }
    if (gamma > 0.0) {
        return -std::expm1(-2.0 * gamma * x) / (-std::expm1(-2.0 * gl));
    }
    const double g = -gamma;
    return std::exp(-2.0 * g * (l - x)) * (-std::expm1(-2.0 * g * x)) / (-std::expm1(-2.0 * g * l));
}

/**
 * @brief Computes overflow-safe perpetual exit probability for lower barrier:
 *        exp(-gamma * x) * sinh(gamma * (l - x)) / sinh(gamma * l).
 */
[[nodiscard]] double perpetual_lower_exit(double x, double l, double gamma) noexcept {
    return perpetual_upper_exit(l - x, l, -gamma);
}

/**
 * @brief Kolmogorov Fourier sine series for double-barrier first-exit (PDF pp. 25-26).
 *
 * Converges rapidly when sigma^2 * T / l^2 >= 0.05.
 */
[[nodiscard]] wheel_status_t double_barrier_kolmogorov(
    double x,
    double l,
    double gamma,
    double sigma,
    double horizon,
    double& out_upper,
    double& out_lower) noexcept {
    const double pi = boost::math::constants::pi<double>();
    const double half_sigma2_t = 0.5 * sigma * sigma * horizon;
    const double gamma2 = gamma * gamma;

    const double lead_upper = perpetual_upper_exit(x, l, gamma);
    const double lead_lower = perpetual_lower_exit(x, l, gamma);

    double sum_upper = 0.0;
    double sum_lower = 0.0;
    bool converged = false;

    for (std::size_t k = 1UZ; k <= kMaxSeriesTerms; ++k) {
        const double kd = static_cast<double>(k);
        const double omega_k = (kd * pi) / l;
        const double alpha_k = 0.5 * sigma * sigma * (gamma2 + omega_k * omega_k);
        const double sin_kx = std::sin(omega_k * x);
        const double base_coeff = (2.0 / l) * (omega_k / (gamma2 + omega_k * omega_k));

        // Combine spatial exponential e^(gamma*(l-x)) or e^(-gamma*x) with e^(-alpha_k*T)
        // in log-space before exp() so large |gamma*l| never overflows!
        const double exp_upper = gamma * (l - x) - alpha_k * horizon;
        const double exp_lower = -gamma * x - alpha_k * horizon;

        const double sign_upper = ((k % 2UZ) == 1UZ) ? 1.0 : -1.0;
        const double term_upper = (exp_upper > -745.0) ? (sign_upper * base_coeff * std::exp(exp_upper) * sin_kx) : 0.0;
        const double term_lower = (exp_lower > -745.0) ? (base_coeff * std::exp(exp_lower) * sin_kx) : 0.0;

        sum_upper += term_upper;
        sum_lower += term_lower;

        if (k >= 5UZ && half_sigma2_t * omega_k * omega_k > 40.0 &&
            std::abs(term_upper) < 1e-15 && std::abs(term_lower) < 1e-15) {
            converged = true;
            break;
        }
    }

    if (!converged) {
        return WHEEL_ERR_NON_CONVERGENT;
    }

    out_upper = std::clamp(lead_upper - sum_upper, 0.0, 1.0);
    out_lower = std::clamp(lead_lower - sum_lower, 0.0, 1.0);
    return WHEEL_OK;
}

/**
 * @brief Kunitomo-Ikeda (1992) method-of-images series for double-barrier first-exit
 *        at ultra-short horizons (sigma^2 * T / l^2 < 0.05).
 *
 * Derived directly from expanding sinh(theta * x) / sinh(theta * l) in Laplace space
 * into alternating reflected single-barrier first-passage CDF terms.
 */
[[nodiscard]] wheel_status_t double_barrier_kunitomo_ikeda(
    double x,
    double l,
    double mu_tilde,
    double sigma,
    double horizon,
    double& out_upper,
    double& out_lower) noexcept {
    const double gamma = mu_tilde / (sigma * sigma);
    const double sqrt_t = std::sqrt(horizon);
    const double denom = sigma * sqrt_t;

    auto scaled_psi = [&](double log_scale, double d, double drift_signed) -> double {
        const double z1 = (-d + drift_signed * horizon) / denom;
        const double z2 = (-d - drift_signed * horizon) / denom;
        const double t1 = exp_times_normal_cdf(log_scale, z1);
        const double t2 = exp_times_normal_cdf(log_scale + (2.0 * drift_signed * d) / (sigma * sigma), z2);
        return t1 + t2;
    };

    double p_upper = 0.0;
    double p_lower = 0.0;
    bool converged = false;

    for (std::size_t n = 0UZ; n < kMaxSeriesTerms; ++n) {
        const double nd = static_cast<double>(n);
        const double two_n_l = 2.0 * nd * l;

        const double up_pos = scaled_psi(-2.0 * gamma * nd * l, two_n_l + (l - x), mu_tilde);
        const double up_neg = scaled_psi(-2.0 * gamma * (nd * l + x), two_n_l + (l + x), mu_tilde);
        const double du = up_pos - up_neg;

        const double lo_pos = scaled_psi(2.0 * gamma * nd * l, two_n_l + x, -mu_tilde);
        const double lo_neg = scaled_psi(2.0 * gamma * (nd * l + (l - x)), two_n_l + (2.0 * l - x), -mu_tilde);
        const double dl = lo_pos - lo_neg;

        p_upper += du;
        p_lower += dl;

        if (n >= 2UZ && std::abs(du) < 1e-15 && std::abs(dl) < 1e-15) {
            converged = true;
            break;
        }
    }

    if (!converged) {
        return WHEEL_ERR_NON_CONVERGENT;
    }

    out_upper = std::clamp(p_upper, 0.0, 1.0);
    out_lower = std::clamp(p_lower, 0.0, 1.0);
    return WHEEL_OK;
}

} // namespace

} // namespace wheel::math::detail

#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wunsafe-buffer-usage"
#endif

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gbm_terminal_brackets(
    double spot,
    double physical_drift,
    double volatility,
    double horizon,
    const double* boundaries,
    size_t num_boundaries,
    double* out_probs) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1UZ || !is_finite(physical_drift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(spot) || !is_positive_finite(volatility) || !is_positive_finite(horizon)) {
            return WHEEL_ERR_DOMAIN;
        }

        const std::span<const double> b(boundaries, num_boundaries);
        if (!is_strictly_increasing_positive(b)) {
            return WHEEL_ERR_DOMAIN;
        }

        const std::span<double> probs(out_probs, num_boundaries + 1UZ);
        const double mu_tilde = physical_drift - 0.5 * volatility * volatility;
        const double mean_log = mu_tilde * horizon;
        const double sd_log = volatility * std::sqrt(horizon);
        const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);

        double prev_cdf = 0.0;
        for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
            const double z = (std::log(b[j] / spot) - mean_log) / sd_log;
            const double cur_cdf = std::clamp(boost::math::cdf(standard_normal, z), prev_cdf, 1.0);
            probs[j] = cur_cdf - prev_cdf;
            prev_cdf = cur_cdf;
        }
        probs[num_boundaries] = std::max(0.0, 1.0 - prev_cdf);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_merton_jump_diffusion_brackets(
    double spot,
    double physical_drift,
    double volatility,
    double horizon,
    double jump_intensity,
    double jump_mean_log,
    double jump_vol_log,
    const double* boundaries,
    size_t num_boundaries,
    double* out_probs,
    wheel_mjd_cumulants_t* out_cumulants) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1UZ || !is_finite(physical_drift) || !is_finite(jump_mean_log)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(spot) || !is_positive_finite(volatility) || !is_positive_finite(horizon) ||
            !is_non_negative_finite(jump_intensity) || !is_non_negative_finite(jump_vol_log)) {
            return WHEEL_ERR_DOMAIN;
        }

        const std::span<const double> b(boundaries, num_boundaries);
        if (!is_strictly_increasing_positive(b)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double mu_j = jump_mean_log;
        const double dj2 = jump_vol_log * jump_vol_log;
        const double kappa = std::expm1(mu_j + 0.5 * dj2);
        if (!is_finite(kappa)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }

        if (out_cumulants != nullptr) {
            const double mu_j2 = mu_j * mu_j;
            const double mu_j3 = mu_j2 * mu_j;
            const double mu_j4 = mu_j2 * mu_j2;
            out_cumulants->variance = horizon * (volatility * volatility + jump_intensity * (mu_j2 + dj2));
            out_cumulants->third_cumulant = jump_intensity * horizon * (mu_j3 + 3.0 * mu_j * dj2);
            out_cumulants->fourth_cumulant =
                jump_intensity * horizon * (mu_j4 + 6.0 * mu_j2 * dj2 + 3.0 * dj2 * dj2);
            out_cumulants->expected_rel_jump_kappa = kappa;
        }

        if (jump_intensity == 0.0) {
            return wheel_math_gbm_terminal_brackets(
                spot, physical_drift, volatility, horizon, boundaries, num_boundaries, out_probs);
        }

        const std::span<double> probs(out_probs, num_boundaries + 1UZ);
        std::fill(probs.begin(), probs.end(), 0.0);

        std::vector<double> log_ratios(num_boundaries);
        for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
            log_ratios[j] = std::log(b[j] / spot);
        }

        const double lambda_t = jump_intensity * horizon;
        const double log_lambda_t = std::log(lambda_t);
        const double base_drift_t = (physical_drift - jump_intensity * kappa - 0.5 * volatility * volatility) * horizon;
        const double base_var_t = volatility * volatility * horizon;
        const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);

        double weight_sum = 0.0;
        for (std::size_t m = 0UZ; m < kMaxSeriesTerms; ++m) {
            const double md = static_cast<double>(m);
            // Physical Poisson weight e^(-lambda*T) * (lambda*T)^m / m! in log-space.
            const double weight = std::exp(-lambda_t + md * log_lambda_t - std::lgamma(md + 1.0));
            weight_sum += weight;

            if (weight > 0.0) {
                const double mean_m = base_drift_t + md * mu_j;
                const double sd_m = std::sqrt(base_var_t + md * dj2);

                double prev_cdf = 0.0;
                for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
                    const double z = (log_ratios[j] - mean_m) / sd_m;
                    const double cur_cdf = std::clamp(boost::math::cdf(standard_normal, z), prev_cdf, 1.0);
                    probs[j] += weight * (cur_cdf - prev_cdf);
                    prev_cdf = cur_cdf;
                }
                probs[num_boundaries] += weight * std::max(0.0, 1.0 - prev_cdf);
            }

            if (md > lambda_t && (1.0 - weight_sum) < 1e-14 && weight < 1e-14) {
                break;
            }
        }

        if (weight_sum < 1.0 - 1e-7) {
            return WHEEL_ERR_NON_CONVERGENT;
        }
        for (double& p : probs) {
            p /= weight_sum;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_single_barrier_touch_prob(
    double spot,
    double barrier,
    double physical_drift,
    double volatility,
    double horizon,
    uint32_t monitoring_steps,
    double* out_touch_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_touch_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(physical_drift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(spot) || !is_positive_finite(barrier) || barrier == spot ||
            !is_positive_finite(volatility) || !is_positive_finite(horizon)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double s = (barrier > spot) ? 1.0 : -1.0;
        double effective_barrier = barrier;
        if (monitoring_steps > 0U) {
            const double dt = horizon / static_cast<double>(monitoring_steps);
            effective_barrier = barrier * std::exp(s * kBgkBeta * volatility * std::sqrt(dt));
        }

        const double log_dist = std::abs(std::log(effective_barrier / spot));
        const double mu_tilde = physical_drift - 0.5 * volatility * volatility;
        *out_touch_prob = single_barrier_psi(log_dist, s * mu_tilde, volatility, horizon);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_single_barrier_perpetual_touch_prob(
    double spot,
    double barrier,
    double physical_drift,
    double volatility,
    double* out_touch_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_touch_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(physical_drift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(spot) || !is_positive_finite(barrier) || barrier == spot ||
            !is_positive_finite(volatility)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double b = std::log(barrier / spot);
        const double s = (b > 0.0) ? 1.0 : -1.0;
        const double mu_tilde = physical_drift - 0.5 * volatility * volatility;

        if (s * mu_tilde >= 0.0) {
            *out_touch_prob = 1.0;
            return WHEEL_OK;
        }

        // Exponent 2 * mu_tilde * b / sigma^2 is strictly negative because s * mu_tilde < 0.
        *out_touch_prob = std::exp((2.0 * mu_tilde * b) / (volatility * volatility));
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_double_barrier_first_exit(
    double spot,
    double lower_barrier,
    double upper_barrier,
    double physical_drift,
    double volatility,
    double horizon,
    uint32_t monitoring_steps,
    wheel_double_barrier_result_t* out_result) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(physical_drift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(lower_barrier) || !is_positive_finite(spot) || !is_positive_finite(upper_barrier) ||
            !(lower_barrier < spot && spot < upper_barrier) ||
            !is_positive_finite(volatility) || !is_positive_finite(horizon)) {
            return WHEEL_ERR_DOMAIN;
        }

        double eff_lower = lower_barrier;
        double eff_upper = upper_barrier;
        if (monitoring_steps > 0U) {
            const double dt = horizon / static_cast<double>(monitoring_steps);
            const double shift = std::exp(kBgkBeta * volatility * std::sqrt(dt));
            eff_upper = upper_barrier * shift;
            eff_lower = lower_barrier / shift;
        }

        const double x = std::log(spot / eff_lower);
        const double l = std::log(eff_upper / eff_lower);
        const double mu_tilde = physical_drift - 0.5 * volatility * volatility;
        const double gamma = mu_tilde / (volatility * volatility);
        const double dimensionless_var = (volatility * volatility * horizon) / (l * l);

        double p_upper = 0.0;
        double p_lower = 0.0;
        const wheel_status_t st =
            (dimensionless_var >= kRegimeSwitchThreshold)
                ? double_barrier_kolmogorov(x, l, gamma, volatility, horizon, p_upper, p_lower)
                : double_barrier_kunitomo_ikeda(x, l, mu_tilde, volatility, horizon, p_upper, p_lower);

        if (st != WHEEL_OK) {
            return st;
        }

        const double p_neither = std::max(0.0, 1.0 - p_upper - p_lower);
        const double total = p_upper + p_lower + p_neither;
        out_result->prob_upper_first = p_upper / total;
        out_result->prob_lower_first = p_lower / total;
        out_result->prob_neither = p_neither / total;
        return WHEEL_OK;
    });
}

} // extern "C"

#if defined(__clang__)
#pragma clang diagnostic pop
#endif
