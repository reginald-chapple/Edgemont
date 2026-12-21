/**
 * @file macro.cpp
 * @brief Implementation of PDF Sections 2.3 & 3.2 macroeconomic discrete ordered models
 *        and continuous indicator range-ladder CDFs.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/macro.h"
#include "wheel_math/validation.hpp"

#include <boost/math/constants/constants.hpp>
#include <boost/math/distributions/normal.hpp>
#include <boost/math/distributions/students_t.hpp>
#include <boost/math/quadrature/gauss_kronrod.hpp>
#include <boost/math/special_functions/owens_t.hpp>

#include <algorithm>
#include <cmath>
#include <concepts>
#include <cstddef>
#include <limits>
#include <span>
#include <vector>

namespace wheel::math::detail {

namespace {

/**
 * @brief Validates that a boundary/cutpoint array is finite and strictly increasing.
 */
[[nodiscard]] bool is_strictly_increasing_finite(std::span<const double> bounds) noexcept {
    for (std::size_t i = 0UZ; i < bounds.size(); ++i) {
        if (!is_finite(bounds[i])) {
            return false;
        }
        if (i > 0UZ && bounds[i] <= bounds[i - 1UZ]) {
            return false;
        }
    }
    return true;
}

/**
 * @brief Telescoping CDF differencing producing exact unit-sum bracket probabilities.
 *
 * Precondition: `bounds` is strictly increasing and `out_probs.size() == bounds.size() + 1`.
 */
template <std::invocable<double> CdfFn>
void telescope_brackets(std::span<const double> bounds,
                        double shift,
                        std::span<double> out_probs,
                        const CdfFn& cdf_fn) {
    double prev_cdf = 0.0;
    for (std::size_t j = 0UZ; j < bounds.size(); ++j) {
        const double cur_cdf = std::clamp(cdf_fn(bounds[j] + shift), prev_cdf, 1.0);
        out_probs[j] = cur_cdf - prev_cdf;
        prev_cdf = cur_cdf;
    }
    out_probs[bounds.size()] = std::max(0.0, 1.0 - prev_cdf);
}

/**
 * @brief Standard logistic CDF Lambda(z) = 1 / (1 + exp(-z)) without overflow.
 */
[[nodiscard]] double logistic_cdf(double z) noexcept {
    if (z >= 0.0) {
        return 1.0 / (1.0 + std::exp(-z));
    }
    const double ez = std::exp(z);
    return ez / (1.0 + ez);
}

/**
 * @brief Standard Azzalini Skew-Normal CDF F_SN(z; 0, 1, alpha) = Phi(z) - 2 * T(z, alpha).
 */
[[nodiscard]] double standard_skew_normal_cdf(double z, double alpha) {
    const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);
    const double phi = boost::math::cdf(standard_normal, z);
    if (alpha == 0.0) {
        return phi;
    }
    const double owen = boost::math::owens_t(z, alpha);
    return std::clamp(phi - 2.0 * owen, 0.0, 1.0);
}

/**
 * @brief Standard Azzalini-Capitanio Skewed-t CDF F_ST(z; 0, 1, alpha, nu).
 *
 * Maps u = tan(theta) to convert the semi-infinite integral into a smooth bounded
 * integral evaluated with 61-point adaptive Gauss-Kronrod quadrature. Integrates the
 * shorter tail (left for z <= 0, right for z > 0) for full tail accuracy.
 */
[[nodiscard]] double standard_skewed_t_cdf(double z, double alpha, double nu) {
    const boost::math::students_t_distribution<double> t_nu(nu);
    if (alpha == 0.0) {
        return boost::math::cdf(t_nu, z);
    }

    const boost::math::students_t_distribution<double> t_nu1(nu + 1.0);
    const double half_pi = boost::math::constants::half_pi<double>();

    const auto transformed_pdf = [&](double theta) -> double {
        const double cos_t = std::cos(theta);
        if (cos_t <= 1e-15) {
            return 0.0;
        }
        const double u = std::tan(theta);
        const double jac = 1.0 / (cos_t * cos_t);
        const double arg = alpha * u * std::sqrt((nu + 1.0) / (nu + u * u));
        const double density = 2.0 * boost::math::pdf(t_nu, u) * boost::math::cdf(t_nu1, arg);
        return density * jac;
    };

    const double theta_z = std::atan(z);
    if (z <= 0.0) {
        const double left_tail = boost::math::quadrature::gauss_kronrod<double, 61>::integrate(
            transformed_pdf, -half_pi, theta_z, 5U, 1e-11);
        return std::clamp(left_tail, 0.0, 1.0);
    }

    const double right_tail = boost::math::quadrature::gauss_kronrod<double, 61>::integrate(
        transformed_pdf, theta_z, half_pi, 5U, 1e-11);
    return std::clamp(1.0 - right_tail, 0.0, 1.0);
}

} // namespace

} // namespace wheel::math::detail

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ordered_probit(
    double latent_index,
    double error_scale,
    const double* cutpoints,
    size_t num_cutpoints,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (cutpoints == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_cutpoints < 1uz || num_cutpoints == std::numeric_limits<std::size_t>::max() ||
            !is_finite(latent_index)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(error_scale)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto tau = unsafe_adopt_c_buffer(cutpoints, num_cutpoints);
        if (!is_strictly_increasing_finite(tau)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_cutpoints + 1uz);
        const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);
        telescope_brackets(tau, 0.0, probs, [&](double cut) -> double {
            return boost::math::cdf(standard_normal, (cut - latent_index) / error_scale);
        });
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ordered_logit(
    double latent_index,
    double error_scale,
    const double* cutpoints,
    size_t num_cutpoints,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (cutpoints == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_cutpoints < 1uz || num_cutpoints == std::numeric_limits<std::size_t>::max() ||
            !is_finite(latent_index)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(error_scale)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto tau = unsafe_adopt_c_buffer(cutpoints, num_cutpoints);
        if (!is_strictly_increasing_finite(tau)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_cutpoints + 1uz);
        telescope_brackets(tau, 0.0, probs, [&](double cut) -> double {
            return logistic_cdf((cut - latent_index) / error_scale);
        });
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_hamilton_jorda_mpp(
    double move_hazard,
    double latent_index,
    double error_scale,
    const double* active_cutpoints,
    size_t num_active_cutpoints,
    size_t hold_index,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (active_cutpoints == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_active_cutpoints < 1uz ||
            num_active_cutpoints >= std::numeric_limits<std::size_t>::max() - 1uz ||
            !is_finite(latent_index)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_probability_closed(move_hazard) || !is_positive_finite(error_scale)) {
            return WHEEL_ERR_DOMAIN;
        }

        const std::size_t num_active_outcomes = num_active_cutpoints + 1uz;
        const std::size_t total_outcomes = num_active_outcomes + 1uz;
        if (hold_index >= total_outcomes) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        std::vector<double> active_probs(num_active_outcomes);
        const wheel_status_t st = wheel_math_ordered_probit(
            latent_index, error_scale, active_cutpoints, num_active_cutpoints, active_probs.data());
        if (st != WHEEL_OK) {
            return st;
        }

        const auto out = unsafe_adopt_c_buffer(out_probs, total_outcomes);
        std::size_t active_idx = 0UZ;
        for (std::size_t i = 0UZ; i < total_outcomes; ++i) {
            if (i == hold_index) {
                out[i] = 1.0 - move_hazard;
            } else {
                out[i] = move_hazard * active_probs[active_idx];
                ++active_idx;
            }
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gaussian_brackets(
    double mean,
    double stddev,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1uz || num_boundaries == std::numeric_limits<std::size_t>::max() ||
            !is_finite(mean) || !is_finite(boundary_shift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(stddev)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto b = unsafe_adopt_c_buffer(boundaries, num_boundaries);
        if (!is_strictly_increasing_finite(b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_boundaries + 1uz);
        const boost::math::normal_distribution<double> dist(mean, stddev);
        telescope_brackets(b, boundary_shift, probs, [&](double y) -> double {
            return boost::math::cdf(dist, y);
        });
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skew_normal_moment_match(
    double target_mean,
    double target_stddev,
    double slant_alpha,
    double* out_location_xi,
    double* out_scale_omega) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_location_xi == nullptr || out_scale_omega == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(target_mean) || !is_finite(slant_alpha)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(target_stddev)) {
            return WHEEL_ERR_DOMAIN;
        }

        // PDF Section 2.3 p. 23:
        // delta = alpha / sqrt(1 + alpha^2)
        // omega = sigma_hat / sqrt(1 - 2 * delta^2 / pi)
        // xi    = mu_hat - omega * delta * sqrt(2 / pi)
        const double delta = slant_alpha / std::hypot(1.0, slant_alpha);
        const double two_div_pi = 2.0 / boost::math::constants::pi<double>();
        const double omega = target_stddev / std::sqrt(1.0 - two_div_pi * delta * delta);
        const double xi = target_mean - omega * delta * std::sqrt(two_div_pi);

        *out_location_xi = xi;
        *out_scale_omega = omega;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skew_normal_cdf(
    double y,
    double location_xi,
    double scale_omega,
    double slant_alpha,
    double* out_cdf) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_cdf == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(y) || !is_finite(location_xi) || !is_finite(slant_alpha)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_omega)) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_cdf = standard_skew_normal_cdf((y - location_xi) / scale_omega, slant_alpha);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skew_normal_brackets(
    double location_xi,
    double scale_omega,
    double slant_alpha,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1uz || num_boundaries == std::numeric_limits<std::size_t>::max() ||
            !is_finite(location_xi) || !is_finite(slant_alpha) ||
            !is_finite(boundary_shift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_omega)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto b = unsafe_adopt_c_buffer(boundaries, num_boundaries);
        if (!is_strictly_increasing_finite(b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_boundaries + 1uz);
        telescope_brackets(b, boundary_shift, probs, [&](double y) -> double {
            return standard_skew_normal_cdf((y - location_xi) / scale_omega, slant_alpha);
        });
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_student_t_brackets(
    double location_mu,
    double scale_s,
    double df_nu,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1uz || num_boundaries == std::numeric_limits<std::size_t>::max() ||
            !is_finite(location_mu) || !is_finite(boundary_shift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_s) || !is_positive_finite(df_nu)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto b = unsafe_adopt_c_buffer(boundaries, num_boundaries);
        if (!is_strictly_increasing_finite(b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_boundaries + 1uz);
        const boost::math::students_t_distribution<double> t_dist(df_nu);
        telescope_brackets(b, boundary_shift, probs, [&](double y) -> double {
            return boost::math::cdf(t_dist, (y - location_mu) / scale_s);
        });
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skewed_t_cdf(
    double y,
    double location_xi,
    double scale_omega,
    double slant_alpha,
    double df_nu,
    double* out_cdf) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_cdf == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(y) || !is_finite(location_xi) || !is_finite(slant_alpha)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_omega) || !is_positive_finite(df_nu)) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_cdf = standard_skewed_t_cdf((y - location_xi) / scale_omega, slant_alpha, df_nu);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skewed_t_brackets(
    double location_xi,
    double scale_omega,
    double slant_alpha,
    double df_nu,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1uz || num_boundaries == std::numeric_limits<std::size_t>::max() ||
            !is_finite(location_xi) || !is_finite(slant_alpha) ||
            !is_finite(boundary_shift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_omega) || !is_positive_finite(df_nu)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto b = unsafe_adopt_c_buffer(boundaries, num_boundaries);
        if (!is_strictly_increasing_finite(b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_boundaries + 1uz);
        telescope_brackets(b, boundary_shift, probs, [&](double y) -> double {
            return standard_skewed_t_cdf((y - location_xi) / scale_omega, slant_alpha, df_nu);
        });
        return WHEEL_OK;
    });
}

} // extern "C"
