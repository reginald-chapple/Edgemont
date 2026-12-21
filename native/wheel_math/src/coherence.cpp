/**
 * @file coherence.cpp
 * @brief Implementation of PDF Section 2.6 simplex operators, fair odds bijections,
 *        and strictly proper calibration scoring rules.
 *
 * @section algorithms Key Numerical Algorithms
 * 1. **Neumaier Compensated Summation:** Used across probability sums, Brier/Log-Loss
 *    accumulators, and Softmax denominators to suppress floating-point drift.
 * 2. **Blanchard-Higham-Higham Algorithm 4.1 (Shifted `log1p` LSE & Softmax):**
 *    Locates maximum index `k_max` with value `m`, accumulates `s = sum_{j != k_max} exp(z_j - m)`,
 *    and computes `LSE = m + log1p(s)` and `p_j = w_j / (1 + s)` so extreme logits and
 *    tiny probability gaps never overflow, underflow, or cancel.
 * 3. **Helmert Orthonormal `ilr` Basis:** Evaluates forward and inverse isometric
 *    log-ratios strictly in log-space using closed-form cumulative sums, avoiding
 *    geometric-mean product overflow on large simplexes.
 * 4. **Piecewise-Linear Exact Grid CRPS:** Integrates `a^2 + a*b + b^2` over each sub-interval
 *    `[z_k, z_{k+1}]` split at `observation` so the Heaviside step discontinuity at
 *    `y_obs` introduces zero quadrature oscillation.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/coherence.h"
#include "wheel_math/validation.hpp"

#include <boost/math/constants/constants.hpp>
#include <boost/math/distributions/normal.hpp>

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>
#include <vector>

namespace wheel::math::detail {

static_assert(std::is_standard_layout_v<wheel_fair_odds_t>,
              "wheel_fair_odds_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_fair_odds_t>,
              "wheel_fair_odds_t must be trivially copyable for C ABI interop");

namespace {

/**
 * @brief Neumaier improved Kahan-Babuška compensated summation accumulator.
 *
 * Handles both small-to-large and large-to-small term orderings without losing
 * low-order mantissa bits during simplex and scoring accumulations.
 */
struct NeumaierSum {
    double sum = 0.0;
    double compensation = 0.0;

    void add(double value) noexcept {
        const double t = sum + value;
        if (std::abs(sum) >= std::abs(value)) {
            compensation += (sum - t) + value;
        } else {
            compensation += (value - t) + sum;
        }
        sum = t;
    }

    [[nodiscard]] double total() const noexcept {
        return sum + compensation;
    }
};

/**
 * @brief Computes Blanchard-Higham-Higham Algorithm 4.1 shifted `log1p` Softmax.
 *
 * Precondition: `scaled_logits` is non-empty and all elements are finite.
 *
 * @param scaled_logits View of pre-scaled logits (gamma * u_i).
 * @param out_probs     Destination span of identical size receiving simplex probabilities.
 * @return Exact `LSE(scaled_logits)`.
 */
[[nodiscard]] double compute_shifted_softmax(std::span<const double> scaled_logits,
                                             std::span<double> out_probs) noexcept {
    std::size_t max_idx = 0UZ;
    double max_val = scaled_logits[0UZ];
    for (std::size_t i = 1UZ; i < scaled_logits.size(); ++i) {
        if (scaled_logits[i] > max_val) {
            max_val = scaled_logits[i];
            max_idx = i;
        }
    }

    NeumaierSum shifted_sum;
    for (std::size_t i = 0UZ; i < scaled_logits.size(); ++i) {
        if (i == max_idx) {
            out_probs[i] = 1.0;
        } else {
            const double weight = std::exp(scaled_logits[i] - max_val);
            out_probs[i] = weight;
            shifted_sum.add(weight);
        }
    }

    const double s = shifted_sum.total();
    const double denom = 1.0 + s;
    for (double& p : out_probs) {
        p /= denom;
    }

    return max_val + std::log1p(s);
}

/**
 * @brief Validates a simplex row and computes smoothed log-probabilities ln(p_i + eps).
 *
 * @param probs             Input probability span (size >= 2).
 * @param smoothing_epsilon Non-negative smoothing constant (if 0, every p_i must be > 0).
 * @param out_log_probs     Output buffer resized to `probs.size()` with finite log values.
 * @return `WHEEL_OK` on success, or domain/argument error code.
 */
[[nodiscard]] wheel_status_t validate_and_log_probs(std::span<const double> probs,
                                                    double smoothing_epsilon,
                                                    std::vector<double>& out_log_probs) {
    if (!is_non_negative_finite(smoothing_epsilon)) {
        return WHEEL_ERR_DOMAIN;
    }

    out_log_probs.resize(probs.size());
    for (std::size_t i = 0UZ; i < probs.size(); ++i) {
        const double p = probs[i];
        if (!is_finite(p)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (smoothing_epsilon == 0.0) {
            if (p <= 0.0) {
                return WHEEL_ERR_DOMAIN;
            }
        } else {
            if (p < 0.0) {
                return WHEEL_ERR_DOMAIN;
            }
        }
        const double smoothed = p + smoothing_epsilon;
        if (smoothed <= 0.0 || !is_finite(smoothed)) {
            return WHEEL_ERR_DOMAIN;
        }
        out_log_probs[i] = std::log(smoothed);
    }
    return WHEEL_OK;
}

/**
 * @brief Validates that a one-hot outcome vector contains only 0.0 or 1.0 and sums to 1.0.
 */
[[nodiscard]] bool is_valid_one_hot_row(std::span<const double> row) noexcept {
    int ones_count = 0;
    for (const double v : row) {
        if (v == 1.0) {
            ++ones_count;
        } else if (v != 0.0) {
            return false;
        }
    }
    return ones_count == 1;
}

/**
 * @brief Exact integral of a linear function squared over [x0, x1]:
 *        integral_{x0}^{x1} (y0 + (y1 - y0) * t)^2 dx = (x1 - x0) * (y0^2 + y0*y1 + y1^2) / 3.
 */
[[nodiscard]] double integrate_linear_squared(double dx, double y0, double y1) noexcept {
    return (dx * (y0 * y0 + y0 * y1 + y1 * y1)) / 3.0;
}

} // namespace

} // namespace wheel::math::detail

// Suppress clang unsafe-buffer-usage strictly at the C ABI span-forging entry points,
// where raw (ptr, count) pairs from extern "C" are immediately wrapped into bounded std::span.
#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wunsafe-buffer-usage"
#endif

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_luce_normalize(
    const double* worths,
    size_t count,
    double* out_probs) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (worths == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::span<const double> v(worths, count);
        const std::span<double> p(out_probs, count);

        // Scale by maximum worth first to avoid sum overflow on very large worths (e.g., 1e305).
        double max_worth = 0.0;
        for (const double w : v) {
            if (!is_positive_finite(w)) {
                return WHEEL_ERR_DOMAIN;
            }
            if (w > max_worth) {
                max_worth = w;
            }
        }

        NeumaierSum scaled_sum;
        for (std::size_t i = 0UZ; i < count; ++i) {
            const double scaled = v[i] / max_worth;
            p[i] = scaled;
            scaled_sum.add(scaled);
        }

        const double denom = scaled_sum.total();
        if (!is_positive_finite(denom)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }

        for (double& prob : p) {
            prob /= denom;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_luce_condition_subset(
    const double* probs,
    size_t count,
    const uint8_t* include_mask,
    double* out_probs) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs == nullptr || include_mask == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::span<const double> in(probs, count);
        const std::span<const uint8_t> mask(include_mask, count);
        const std::span<double> out(out_probs, count);

        NeumaierSum subset_sum;
        std::size_t included_count = 0UZ;
        for (std::size_t i = 0UZ; i < count; ++i) {
            if (!is_non_negative_finite(in[i])) {
                return WHEEL_ERR_DOMAIN;
            }
            if (mask[i] != 0U) {
                subset_sum.add(in[i]);
                ++included_count;
            }
        }

        const double denom = subset_sum.total();
        if (included_count == 0UZ || !is_positive_finite(denom)) {
            return WHEEL_ERR_DOMAIN;
        }

        for (std::size_t i = 0UZ; i < count; ++i) {
            out[i] = (mask[i] != 0U) ? (in[i] / denom) : 0.0;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_softmax(
    const double* logits,
    size_t count,
    double inverse_temperature,
    double* out_probs,
    double* out_lse) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (logits == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(inverse_temperature)) {
            return WHEEL_ERR_DOMAIN;
        }

        const std::span<const double> u(logits, count);
        const std::span<double> p(out_probs, count);

        std::vector<double> scaled(count);
        for (std::size_t i = 0UZ; i < count; ++i) {
            if (!is_finite(u[i])) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
            const double z = inverse_temperature * u[i];
            if (!is_finite(z)) {
                return WHEEL_ERR_NUMERICAL_OVERFLOW;
            }
            scaled[i] = z;
        }

        const double lse = compute_shifted_softmax(scaled, p);
        if (!is_finite(lse)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }
        if (out_lse != nullptr) {
            *out_lse = lse;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_alr_forward(
    const double* probs,
    size_t count,
    double smoothing_epsilon,
    double* out_alr) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs == nullptr || out_alr == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        std::vector<double> log_p;
        const wheel_status_t st =
            validate_and_log_probs(std::span<const double>(probs, count), smoothing_epsilon, log_p);
        if (st != WHEEL_OK) {
            return st;
        }

        const std::span<double> y(out_alr, count - 1UZ);
        const double log_ref = log_p[count - 1UZ];
        for (std::size_t i = 0UZ; i < count - 1UZ; ++i) {
            y[i] = log_p[i] - log_ref;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_alr_inverse(
    const double* alr,
    size_t alr_count,
    double* out_probs) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (alr == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (alr_count < 1UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::span<const double> y(alr, alr_count);
        const std::span<double> p(out_probs, alr_count + 1UZ);

        std::vector<double> logits(alr_count + 1UZ, 0.0);
        for (std::size_t i = 0UZ; i < alr_count; ++i) {
            if (!is_finite(y[i])) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
            logits[i] = y[i];
        }
        logits[alr_count] = 0.0;

        const double lse = compute_shifted_softmax(logits, p);
        return is_finite(lse) ? WHEEL_OK : WHEEL_ERR_NUMERICAL_OVERFLOW;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ilr_forward(
    const double* probs,
    size_t count,
    double smoothing_epsilon,
    double* out_ilr) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs == nullptr || out_ilr == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        std::vector<double> log_p;
        const wheel_status_t st =
            validate_and_log_probs(std::span<const double>(probs, count), smoothing_epsilon, log_p);
        if (st != WHEEL_OK) {
            return st;
        }

        // Standard orthonormal Helmert sub-matrix basis (Egozcue et al. 2003):
        // z_i = sqrt((n - 1 - i) / (n - i)) * (ln(p_i) - mean_{j=i+1..n-1}(ln(p_j)))
        const std::span<double> z(out_ilr, count - 1UZ);
        NeumaierSum suffix_sum;
        suffix_sum.add(log_p[count - 1UZ]);

        for (std::size_t rev = 1UZ; rev < count; ++rev) {
            const std::size_t i = count - 1UZ - rev;
            const double remaining = static_cast<double>(rev);
            const double mean_tail = suffix_sum.total() / remaining;
            const double scale = std::sqrt(remaining / (remaining + 1.0));
            z[i] = scale * (log_p[i] - mean_tail);
            suffix_sum.add(log_p[i]);
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ilr_inverse(
    const double* ilr,
    size_t ilr_count,
    double* out_probs) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (ilr == nullptr || out_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (ilr_count < 1UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::size_t n = ilr_count + 1UZ;
        const std::span<const double> z(ilr, ilr_count);
        const std::span<double> p(out_probs, n);

        for (const double coord : z) {
            if (!is_finite(coord)) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
        }

        // Transpose of the Helmert basis maps z in R^(n-1) to centered log-ratios (clr) in R^n,
        // then shifted LSE softmax projects exp(clr) onto int(Delta^(n-1)).
        std::vector<double> clr(n, 0.0);
        double running_neg_sum = 0.0;
        for (std::size_t i = 0UZ; i < ilr_count; ++i) {
            const double remaining = static_cast<double>(n - 1UZ - i);
            const double scale = std::sqrt(remaining / (remaining + 1.0));
            clr[i] = running_neg_sum + scale * z[i];
            running_neg_sum -= (scale / remaining) * z[i];
        }
        clr[n - 1UZ] = running_neg_sum;

        const double lse = compute_shifted_softmax(clr, p);
        return is_finite(lse) ? WHEEL_OK : WHEEL_ERR_NUMERICAL_OVERFLOW;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_probability_to_odds(
    double probability,
    wheel_fair_odds_t* out_odds) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_odds == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_probability_open(probability)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double complement = 1.0 - probability;
        const double decimal_odds = 1.0 / probability;
        const double fractional_odds = complement / probability;
        const double american_odds = (probability > 0.5)
                                         ? (-100.0 * probability / complement)
                                         : (100.0 * complement / probability);

        if (!is_finite(decimal_odds) || !is_finite(fractional_odds) || !is_finite(american_odds)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }

        out_odds->probability = probability;
        out_odds->decimal_odds = decimal_odds;
        out_odds->fractional_odds = fractional_odds;
        out_odds->american_odds = american_odds;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_decimal_odds_to_probability(
    double decimal_odds,
    double* out_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(decimal_odds) || decimal_odds <= 1.0) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_prob = 1.0 / decimal_odds;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_fractional_odds_to_probability(
    double fractional_odds,
    double* out_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_positive_finite(fractional_odds)) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_prob = 1.0 / (1.0 + fractional_odds);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_american_odds_to_probability(
    double american_odds,
    double* out_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(american_odds)) {
            return WHEEL_ERR_DOMAIN;
        }

        if (american_odds <= -100.0) {
            const double mag = -american_odds;
            *out_prob = mag / (mag + 100.0);
            return WHEEL_OK;
        }
        if (american_odds >= 100.0) {
            *out_prob = 100.0 / (american_odds + 100.0);
            return WHEEL_OK;
        }
        return WHEEL_ERR_DOMAIN;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_simplex_to_odds(
    const double* probs,
    size_t count,
    double tolerance,
    wheel_fair_odds_t* out_odds,
    double* out_prob_sum,
    double* out_implied_sum) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs == nullptr || out_odds == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(tolerance)) {
            return WHEEL_ERR_DOMAIN;
        }

        const std::span<const double> p(probs, count);
        const std::span<wheel_fair_odds_t> odds(out_odds, count);

        NeumaierSum prob_sum;
        for (const double pi : p) {
            if (!is_probability_open(pi)) {
                return WHEEL_ERR_DOMAIN;
            }
            prob_sum.add(pi);
        }

        const double total_p = prob_sum.total();
        if (std::abs(total_p - 1.0) > tolerance) {
            return WHEEL_ERR_DOMAIN;
        }

        NeumaierSum implied_sum;
        for (std::size_t i = 0UZ; i < count; ++i) {
            const wheel_status_t st = wheel_math_probability_to_odds(p[i], &odds[i]);
            if (st != WHEEL_OK) {
                return st;
            }
            implied_sum.add(1.0 / odds[i].decimal_odds);
        }

        if (out_prob_sum != nullptr) {
            *out_prob_sum = total_p;
        }
        if (out_implied_sum != nullptr) {
            *out_implied_sum = implied_sum.total();
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_brier_multi(
    const double* probs_flat,
    const double* outcomes_flat,
    size_t num_events,
    size_t num_classes,
    double* out_brier) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs_flat == nullptr || outcomes_flat == nullptr || out_brier == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_events < 1UZ || num_classes < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (num_events > (std::numeric_limits<std::size_t>::max() / num_classes)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::size_t total_elems = num_events * num_classes;
        const std::span<const double> probs(probs_flat, total_elems);
        const std::span<const double> outcomes(outcomes_flat, total_elems);

        NeumaierSum total_sq_err;
        for (std::size_t t = 0UZ; t < num_events; ++t) {
            const std::size_t offset = t * num_classes;
            const auto o_row = outcomes.subspan(offset, num_classes);
            if (!is_valid_one_hot_row(o_row)) {
                return WHEEL_ERR_DOMAIN;
            }

            const auto p_row = probs.subspan(offset, num_classes);
            for (std::size_t i = 0UZ; i < num_classes; ++i) {
                if (!is_probability_closed(p_row[i])) {
                    return WHEEL_ERR_DOMAIN;
                }
                const double diff = p_row[i] - o_row[i];
                total_sq_err.add(diff * diff);
            }
        }

        *out_brier = total_sq_err.total() / static_cast<double>(num_events);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_brier_binary(
    const double* probs,
    const double* outcomes,
    size_t num_events,
    double* out_brier) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs == nullptr || outcomes == nullptr || out_brier == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_events < 1UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::span<const double> p(probs, num_events);
        const std::span<const double> o(outcomes, num_events);

        NeumaierSum total_sq_err;
        for (std::size_t t = 0UZ; t < num_events; ++t) {
            if (!is_probability_closed(p[t]) || (o[t] != 0.0 && o[t] != 1.0)) {
                return WHEEL_ERR_DOMAIN;
            }
            const double diff = p[t] - o[t];
            total_sq_err.add(diff * diff);
        }

        *out_brier = total_sq_err.total() / static_cast<double>(num_events);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_log_loss(
    const double* probs_flat,
    const double* outcomes_flat,
    size_t num_events,
    size_t num_classes,
    double min_prob_clamp,
    double* out_log_loss) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (probs_flat == nullptr || outcomes_flat == nullptr || out_log_loss == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_events < 1UZ || num_classes < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(min_prob_clamp) || min_prob_clamp >= 0.5) {
            return WHEEL_ERR_DOMAIN;
        }
        if (num_events > (std::numeric_limits<std::size_t>::max() / num_classes)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::size_t total_elems = num_events * num_classes;
        const std::span<const double> probs(probs_flat, total_elems);
        const std::span<const double> outcomes(outcomes_flat, total_elems);

        NeumaierSum total_nll;
        for (std::size_t t = 0UZ; t < num_events; ++t) {
            const std::size_t offset = t * num_classes;
            const auto o_row = outcomes.subspan(offset, num_classes);
            if (!is_valid_one_hot_row(o_row)) {
                return WHEEL_ERR_DOMAIN;
            }

            const auto p_row = probs.subspan(offset, num_classes);
            for (std::size_t i = 0UZ; i < num_classes; ++i) {
                if (!is_probability_closed(p_row[i])) {
                    return WHEEL_ERR_DOMAIN;
                }
                if (o_row[i] == 1.0) {
                    const double effective_p = std::max(p_row[i], min_prob_clamp);
                    if (effective_p <= 0.0) {
                        return WHEEL_ERR_DOMAIN;
                    }
                    total_nll.add(-std::log(effective_p));
                }
            }
        }

        *out_log_loss = total_nll.total() / static_cast<double>(num_events);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_crps_gaussian(
    double mean,
    double stddev,
    double observation,
    double* out_crps) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_crps == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(mean) || !is_finite(observation)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(stddev)) {
            return WHEEL_ERR_DOMAIN;
        }

        const boost::math::normal_distribution<double> standard_normal(0.0, 1.0);
        const double z = (observation - mean) / stddev;
        const double phi_cdf = boost::math::cdf(standard_normal, z);
        const double phi_pdf = boost::math::pdf(standard_normal, z);
        const double inv_sqrt_pi = boost::math::constants::one_div_root_pi<double>();

        // Exact closed form (PDF p. 34): sigma * [z*(2*Phi(z) - 1) + 2*phi(z) - 1/sqrt(pi)]
        const double crps = stddev * (z * (2.0 * phi_cdf - 1.0) + 2.0 * phi_pdf - inv_sqrt_pi);
        *out_crps = (crps < 0.0) ? 0.0 : crps;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_crps_from_cdf_grid(
    const double* grid_z,
    const double* cdf_values,
    size_t grid_count,
    double observation,
    double* out_crps) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (grid_z == nullptr || cdf_values == nullptr || out_crps == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (grid_count < 2UZ || !is_finite(observation)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::span<const double> z(grid_z, grid_count);
        const std::span<const double> f(cdf_values, grid_count);

        for (std::size_t k = 0UZ; k < grid_count; ++k) {
            if (!is_finite(z[k]) || !is_probability_closed(f[k])) {
                return WHEEL_ERR_DOMAIN;
            }
            if (k > 0UZ) {
                if (z[k] <= z[k - 1UZ]) {
                    return WHEEL_ERR_INVALID_ARGUMENT;
                }
                if (f[k] < f[k - 1UZ]) {
                    return WHEEL_ERR_DOMAIN;
                }
            }
        }

        // Integrate (F(x) - 1{x >= y_obs})^2 over [z[0], z[grid_count - 1]],
        // splitting the straddling interval cleanly at observation so the step jump is exact.
        NeumaierSum integral;
        for (std::size_t k = 0UZ; k + 1UZ < grid_count; ++k) {
            const double x0 = z[k];
            const double x1 = z[k + 1UZ];
            const double f0 = f[k];
            const double f1 = f[k + 1UZ];

            if (x1 <= observation) {
                integral.add(integrate_linear_squared(x1 - x0, f0, f1));
            } else if (x0 >= observation) {
                integral.add(integrate_linear_squared(x1 - x0, f0 - 1.0, f1 - 1.0));
            } else {
                const double t = (observation - x0) / (x1 - x0);
                const double f_obs = f0 + t * (f1 - f0);
                integral.add(integrate_linear_squared(observation - x0, f0, f_obs));
                integral.add(integrate_linear_squared(x1 - observation, f_obs - 1.0, f1 - 1.0));
            }
        }

        // If observation lies outside the tabulated grid, add the exact tail mismatch
        // where F(x) == 0 below z[0] or F(x) == 1 above z[grid_count - 1].
        if (observation < z.front()) {
            integral.add(z.front() - observation);
        } else if (observation > z.back()) {
            integral.add(observation - z.back());
        }

        *out_crps = integral.total();
        return WHEEL_OK;
    });
}

} // extern "C"

#if defined(__clang__)
#pragma clang diagnostic pop
#endif
