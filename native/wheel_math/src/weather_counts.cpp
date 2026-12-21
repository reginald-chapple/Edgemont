/**
 * @file weather_counts.cpp
 * @brief Implementation of PDF Section 2.5 weather/climate models (EMOS, BMA, ZIG, CSG, GEV),
 *        discrete count brackets (Poisson, Negative Binomial, CMP), and Weibull / Competing-Risks CIF.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/weather_counts.h"
#include "wheel_math/validation.hpp"

#include <boost/math/distributions/normal.hpp>
#include <boost/math/quadrature/gauss_kronrod.hpp>
#include <boost/math/special_functions/beta.hpp>
#include <boost/math/special_functions/gamma.hpp>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace wheel::math::detail {

namespace {

inline constexpr std::size_t kMaxCmpTerms = 200'000UZ;

/**
 * @brief Evaluates Fisher-Tippett GEV CDF with smooth Gumbel limit as |xi| -> 0.
 */
[[nodiscard]] double eval_gev_cdf(double y, double mu, double sigma, double xi) noexcept {
    const double z = (y - mu) / sigma;
    if (std::abs(xi) < 1e-8) {
        // Gumbel limit: exp(-exp(-z))
        const double inner = -z;
        if (inner > 709.0) {
            return 0.0;
        }
        if (inner < -709.0) {
            return 1.0;
        }
        return std::exp(-std::exp(inner));
    }

    const double base = 1.0 + xi * z;
    if (base <= 0.0) {
        return (xi > 0.0) ? 0.0 : 1.0;
    }

    // Evaluate exp(-base^(-1/xi)) safely in log-space.
    const double log_term = -(1.0 / xi) * std::log(base);
    if (log_term > 709.0) {
        return 0.0;
    }
    if (log_term < -709.0) {
        return 1.0;
    }
    return std::exp(-std::exp(log_term));
}

template <typename T>
[[nodiscard]] bool is_strictly_increasing(std::span<const T> values) noexcept {
    for (std::size_t i = 1UZ; i < values.size(); ++i) {
        if (values[i] <= values[i - 1UZ]) {
            return false;
        }
    }
    return true;
}

} // namespace

} // namespace wheel::math::detail

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_emos_temperature_brackets(
    const double* ensemble_forecasts,
    const double* member_weights,
    size_t num_members,
    double bias_a,
    double spread_c,
    double spread_d,
    const int32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs,
    double* out_emos_mean,
    double* out_emos_stddev) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (ensemble_forecasts == nullptr || upper_bounds_inclusive == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_members < 1uz || num_upper_bounds < 1uz ||
            num_upper_bounds == std::numeric_limits<std::size_t>::max() || !is_finite(bias_a)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(spread_c) || !is_non_negative_finite(spread_d)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto x = unsafe_adopt_c_buffer(ensemble_forecasts, num_members);
        const auto uppers = unsafe_adopt_c_buffer(upper_bounds_inclusive, num_upper_bounds);
        if (!is_strictly_increasing(uppers)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        // Welford ensemble mean & sample variance S^2.
        double raw_mean = 0.0;
        double m2 = 0.0;
        for (std::size_t r = 0UZ; r < num_members; ++r) {
            if (!is_finite(x[r])) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
            const double delta = x[r] - raw_mean;
            raw_mean += delta / static_cast<double>(r + 1UZ);
            m2 += delta * (x[r] - raw_mean);
        }
        const double ensemble_var = (num_members > 1UZ) ? (m2 / static_cast<double>(num_members - 1UZ)) : 0.0;

        double mu_e = bias_a;
        if (member_weights == nullptr) {
            mu_e += raw_mean;
        } else {
            const auto b = unsafe_adopt_c_buffer(member_weights, num_members);
            for (std::size_t r = 0uz; r < num_members; ++r) {
                if (!is_non_negative_finite(b[r])) {
                    return WHEEL_ERR_DOMAIN;
                }
                mu_e += b[r] * x[r];
            }
        }

        const double var_e = spread_c + spread_d * ensemble_var;
        if (!is_positive_finite(var_e)) {
            return WHEEL_ERR_DOMAIN;
        }
        const double sigma_e = std::sqrt(var_e);

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_upper_bounds + 1uz);
        const boost::math::normal_distribution<double> dist(mu_e, sigma_e);
        double prev_cdf = 0.0;
        for (std::size_t j = 0UZ; j < num_upper_bounds; ++j) {
            // Exact NWS +/-0.5 degree integer-rounding continuity bound (PDF p. 28).
            const double bound = static_cast<double>(uppers[j]) + 0.5;
            const double cur_cdf = std::clamp(boost::math::cdf(dist, bound), prev_cdf, 1.0);
            probs[j] = cur_cdf - prev_cdf;
            prev_cdf = cur_cdf;
        }
        probs[num_upper_bounds] = std::max(0.0, 1.0 - prev_cdf);

        if (out_emos_mean != nullptr) {
            *out_emos_mean = mu_e;
        }
        if (out_emos_stddev != nullptr) {
            *out_emos_stddev = sigma_e;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_bma_normal_mixture_brackets(
    const double* component_means,
    const double* component_weights,
    size_t num_components,
    double common_stddev,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (component_means == nullptr || component_weights == nullptr || boundaries == nullptr ||
            out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_components < 1uz || num_boundaries < 1uz ||
            num_boundaries == std::numeric_limits<std::size_t>::max() || !is_finite(boundary_shift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(common_stddev)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto means = unsafe_adopt_c_buffer(component_means, num_components);
        const auto weights = unsafe_adopt_c_buffer(component_weights, num_components);
        const auto bounds = unsafe_adopt_c_buffer(boundaries, num_boundaries);

        double weight_sum = 0.0;
        for (std::size_t r = 0UZ; r < num_components; ++r) {
            if (!is_finite(means[r])) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
            if (!is_positive_finite(weights[r])) {
                return WHEEL_ERR_DOMAIN;
            }
            weight_sum += weights[r];
        }
        for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
            if (!is_finite(bounds[j]) || (j > 0UZ && bounds[j] <= bounds[j - 1UZ])) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_boundaries + 1uz);
        const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);
        double prev_cdf = 0.0;
        for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
            const double y = bounds[j] + boundary_shift;
            double mix_cdf = 0.0;
            for (std::size_t r = 0UZ; r < num_components; ++r) {
                mix_cdf += (weights[r] / weight_sum) * boost::math::cdf(standard_normal, (y - means[r]) / common_stddev);
            }
            const double cur_cdf = std::clamp(mix_cdf, prev_cdf, 1.0);
            probs[j] = cur_cdf - prev_cdf;
            prev_cdf = cur_cdf;
        }
        probs[num_boundaries] = std::max(0.0, 1.0 - prev_cdf);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_zig_cdf(
    double y,
    double dry_mass_q0,
    double shape_alpha,
    double scale_beta,
    double* out_cdf) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_cdf == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(y)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(dry_mass_q0) || dry_mass_q0 >= 1.0 ||
            !is_positive_finite(shape_alpha) || !is_positive_finite(scale_beta)) {
            return WHEEL_ERR_DOMAIN;
        }

        if (y < 0.0) {
            *out_cdf = 0.0;
            return WHEEL_OK;
        }
        if (y == 0.0) {
            *out_cdf = dry_mass_q0;
            return WHEEL_OK;
        }

        const double gamma_cdf = boost::math::gamma_p(shape_alpha, y / scale_beta);
        *out_cdf = std::clamp(dry_mass_q0 + (1.0 - dry_mass_q0) * gamma_cdf, 0.0, 1.0);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_csg_cdf(
    double y,
    double shape_kappa,
    double scale_theta,
    double shift_delta,
    double* out_cdf) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_cdf == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(y)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(shape_kappa) || !is_positive_finite(scale_theta) ||
            !is_non_negative_finite(shift_delta)) {
            return WHEEL_ERR_DOMAIN;
        }

        if (y < 0.0) {
            *out_cdf = 0.0;
            return WHEEL_OK;
        }

        const double z = (y + shift_delta) / scale_theta;
        *out_cdf = (z <= 0.0) ? 0.0 : std::clamp(boost::math::gamma_p(shape_kappa, z), 0.0, 1.0);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gev_cdf(
    double y,
    double location_mu,
    double scale_sigma,
    double shape_xi,
    double* out_cdf) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_cdf == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(y) || !is_finite(location_mu) || !is_finite(shape_xi)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_sigma)) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_cdf = eval_gev_cdf(y, location_mu, scale_sigma, shape_xi);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gev_brackets(
    double location_mu,
    double scale_sigma,
    double shape_xi,
    const double* boundaries,
    size_t num_boundaries,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (boundaries == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_boundaries < 1uz || num_boundaries == std::numeric_limits<std::size_t>::max() ||
            !is_finite(location_mu) || !is_finite(shape_xi)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale_sigma)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto b = unsafe_adopt_c_buffer(boundaries, num_boundaries);
        for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
            if (!is_finite(b[j]) || (j > 0UZ && b[j] <= b[j - 1UZ])) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_boundaries + 1uz);
        double prev_cdf = 0.0;
        for (std::size_t j = 0UZ; j < num_boundaries; ++j) {
            const double cur_cdf = std::clamp(eval_gev_cdf(b[j], location_mu, scale_sigma, shape_xi), prev_cdf, 1.0);
            probs[j] = cur_cdf - prev_cdf;
            prev_cdf = cur_cdf;
        }
        probs[num_boundaries] = std::max(0.0, 1.0 - prev_cdf);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_poisson_count_brackets(
    double integrated_rate,
    const uint32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (upper_bounds_inclusive == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_upper_bounds < 1uz || num_upper_bounds == std::numeric_limits<std::size_t>::max()) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(integrated_rate)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto uppers = unsafe_adopt_c_buffer(upper_bounds_inclusive, num_upper_bounds);
        if (!is_strictly_increasing(uppers)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_upper_bounds + 1uz);
        double prev_cdf = 0.0;
        for (std::size_t j = 0UZ; j < num_upper_bounds; ++j) {
            // Exact Poisson CDF P(N <= d) = Q(d + 1, Lambda) = gamma_q(d + 1, Lambda).
            const double cur_cdf =
                std::clamp(boost::math::gamma_q(static_cast<double>(uppers[j]) + 1.0, integrated_rate), prev_cdf, 1.0);
            probs[j] = cur_cdf - prev_cdf;
            prev_cdf = cur_cdf;
        }
        probs[num_upper_bounds] = std::max(0.0, 1.0 - prev_cdf);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_count_brackets(
    double mean,
    double dispersion_r,
    const uint32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (upper_bounds_inclusive == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_upper_bounds < 1uz || num_upper_bounds == std::numeric_limits<std::size_t>::max()) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(mean) || !is_positive_finite(dispersion_r)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto uppers = unsafe_adopt_c_buffer(upper_bounds_inclusive, num_upper_bounds);
        if (!is_strictly_increasing(uppers)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_upper_bounds + 1uz);
        const double p_success = dispersion_r / (dispersion_r + mean);
        double prev_cdf = 0.0;
        for (std::size_t j = 0UZ; j < num_upper_bounds; ++j) {
            // Exact Negative Binomial CDF P(N <= d) = I_{p_success}(r, d + 1).
            const double cur_cdf =
                std::clamp(boost::math::ibeta(dispersion_r, static_cast<double>(uppers[j]) + 1.0, p_success),
                           prev_cdf,
                           1.0);
            probs[j] = cur_cdf - prev_cdf;
            prev_cdf = cur_cdf;
        }
        probs[num_upper_bounds] = std::max(0.0, 1.0 - prev_cdf);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_cmp_count_brackets(
    double theta,
    double dispersion_eta,
    const uint32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs,
    double* out_log_z) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (upper_bounds_inclusive == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_upper_bounds < 1uz || num_upper_bounds == std::numeric_limits<std::size_t>::max()) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(theta) || !is_non_negative_finite(dispersion_eta)) {
            return WHEEL_ERR_DOMAIN;
        }
        // CMP diverges when eta == 0 and theta >= 1 (geometric series sum theta^m).
        if (dispersion_eta == 0.0 && theta >= 1.0) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto uppers = unsafe_adopt_c_buffer(upper_bounds_inclusive, num_upper_bounds);
        if (!is_strictly_increasing(uppers)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const double log_theta = std::log(theta);
        const double mode_est = (dispersion_eta > 0.0) ? std::pow(theta, 1.0 / dispersion_eta) : 0.0;
        if (!is_finite(mode_est) || mode_est > static_cast<double>(kMaxCmpTerms) * 0.5) {
            return WHEEL_ERR_NON_CONVERGENT;
        }

        std::vector<double> log_terms;
        log_terms.reserve(std::min<std::size_t>(
            kMaxCmpTerms,
            std::max<std::size_t>(static_cast<std::size_t>(uppers.back()) + 32UZ,
                                  static_cast<std::size_t>(mode_est) + 128UZ)));

        double max_log = -std::numeric_limits<double>::infinity();
        bool converged = false;
        const std::size_t min_terms =
            std::max<std::size_t>(static_cast<std::size_t>(uppers.back()) + 1UZ,
                                  static_cast<std::size_t>(std::ceil(mode_est)) + 16UZ);

        for (std::size_t m = 0uz; m < kMaxCmpTerms; ++m) {
            const auto md = static_cast<double>(m);
            const double lt = md * log_theta - dispersion_eta * ln_gamma_positive(md + 1.0);
            if (!is_finite(lt)) {
                return WHEEL_ERR_NUMERICAL_OVERFLOW;
            }
            log_terms.push_back(lt);
            if (lt > max_log) {
                max_log = lt;
            }
            if (m >= min_terms && (lt - max_log) < -37.0) {
                converged = true;
                break;
            }
        }

        if (!converged) {
            return WHEEL_ERR_NON_CONVERGENT;
        }

        double scaled_z = 0.0;
        for (const double lt : log_terms) {
            scaled_z += std::exp(lt - max_log);
        }
        const double log_z = max_log + std::log(scaled_z);

        const auto probs = unsafe_adopt_c_buffer(out_probs, num_upper_bounds + 1uz);
        std::ranges::fill(probs, 0.0);

        std::size_t bracket = 0UZ;
        for (std::size_t m = 0UZ; m < log_terms.size(); ++m) {
            while (bracket < num_upper_bounds && m > static_cast<std::size_t>(uppers[bracket])) {
                ++bracket;
            }
            probs[bracket] += std::exp(log_terms[m] - log_z);
        }

        // Normalize residual rounding so simplex sum is exact.
        double total = 0.0;
        for (const double p : probs) {
            total += p;
        }
        for (double& p : probs) {
            p /= total;
        }

        if (out_log_z != nullptr) {
            *out_log_z = log_z;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_weibull_conditional_completion(
    double scale_lambda,
    double shape_k,
    double elapsed_t0,
    double deadline_t,
    double* out_prob_occur) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob_occur == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(scale_lambda) || !is_positive_finite(shape_k) ||
            !is_non_negative_finite(elapsed_t0) || !is_positive_finite(deadline_t) ||
            !(deadline_t > elapsed_t0)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double h0 = (elapsed_t0 == 0.0) ? 0.0 : std::pow(elapsed_t0 / scale_lambda, shape_k);
        const double ht = std::pow(deadline_t / scale_lambda, shape_k);
        const double delta = h0 - ht; // strictly negative
        *out_prob_occur = std::clamp(-std::expm1(delta), 0.0, 1.0);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_competing_risks_cif(
    const double* scales_lambda,
    const double* shapes_k,
    size_t num_milestones,
    double deadline_t,
    double* out_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (scales_lambda == nullptr || shapes_k == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_milestones < 1uz || num_milestones == std::numeric_limits<std::size_t>::max()) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(deadline_t)) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto lambdas = unsafe_adopt_c_buffer(scales_lambda, num_milestones);
        const auto ks = unsafe_adopt_c_buffer(shapes_k, num_milestones);
        const auto probs = unsafe_adopt_c_buffer(out_probs, num_milestones + 1uz);

        bool all_exponential = true;
        double k_min = 1.0;
        for (std::size_t j = 0UZ; j < num_milestones; ++j) {
            if (!is_positive_finite(lambdas[j]) || !is_positive_finite(ks[j])) {
                return WHEEL_ERR_DOMAIN;
            }
            if (std::abs(ks[j] - 1.0) > 1e-12) {
                all_exponential = false;
            }
            if (ks[j] < k_min) {
                k_min = ks[j];
            }
        }

        // Exact closed-form Exponential fast-path (PDF p. 31).
        if (all_exponential) {
            double total_rate = 0.0;
            for (const double lam : lambdas) {
                total_rate += 1.0 / lam;
            }
            const double p_none = std::exp(-total_rate * deadline_t);
            const double p_any = -std::expm1(-total_rate * deadline_t);
            for (std::size_t j = 0UZ; j < num_milestones; ++j) {
                probs[j] = ((1.0 / lambdas[j]) / total_rate) * p_any;
            }
            probs[num_milestones] = p_none;
            return WHEEL_OK;
        }

        // Composite cumulative hazard H_tot(u) = sum_m (u / lambda_m)^k_m.
        auto h_tot = [&](double u) -> double {
            double sum = 0.0;
            for (std::size_t m = 0UZ; m < num_milestones; ++m) {
                sum += std::pow(u / lambdas[m], ks[m]);
            }
            return sum;
        };

        const double p_none = std::exp(-h_tot(deadline_t));
        const double inv_kmin = 1.0 / k_min;

        // Substitute u = T * s^(1 / k_min) so du = (T / k_min) * s^(1/k_min - 1) ds.
        // Then h_j(u) * du = (k_j / k_min) * (T / lambda_j)^k_j * s^(k_j / k_min - 1) ds,
        // which has exponent (k_j / k_min - 1) >= 0 everywhere on [0, 1] — zero singularity at s = 0!
        double sum_cifs = 0.0;
        for (std::size_t j = 0UZ; j < num_milestones; ++j) {
            const double scale_coeff = (ks[j] / k_min) * std::pow(deadline_t / lambdas[j], ks[j]);
            const double s_power = (ks[j] / k_min) - 1.0;

            const auto integrand = [&](double s) -> double {
                if (s <= 0.0) {
                    return (s_power == 0.0) ? scale_coeff : 0.0;
                }
                const double u = deadline_t * std::pow(s, inv_kmin);
                const double surv = std::exp(-h_tot(u));
                const double sp = (s_power == 0.0) ? 1.0 : std::pow(s, s_power);
                return scale_coeff * sp * surv;
            };

            const double cif_j = boost::math::quadrature::gauss_kronrod<double, 61>::integrate(
                integrand, 0.0, 1.0, 5U, 1e-11);
            probs[j] = std::max(0.0, cif_j);
            sum_cifs += probs[j];
        }

        const double total = sum_cifs + p_none;
        for (std::size_t j = 0UZ; j < num_milestones; ++j) {
            probs[j] /= total;
        }
        probs[num_milestones] = p_none / total;
        return WHEEL_OK;
    });
}

} // extern "C"
