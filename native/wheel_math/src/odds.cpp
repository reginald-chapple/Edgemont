/**
 * @file odds.cpp
 * @brief ISO C++23 implementation of prediction-market microstructure, overround
 *        removal, combinatorial coherence auditing, and robust multi-outcome Kelly sizing.
 *
 * @section overview Architecture & Numerical Guarantees
 * - Uses Neumaier compensated summation (`NeumaierSum`) across all simplex and
 *   Kelly objective/gradient accumulations to avoid catastrophic cancellation.
 * - Zero dynamic heap allocations (`std::vector`, `operator new`) on every kernel;
 *   all working arrays slice caller-provided scratch buffers.
 * - Every exported `extern "C"` entry point runs inside `ffi_guard` so no C++
 *   exception can ever cross the ABI boundary.
 */

#include "wheel_math/odds.h"
#include "wheel_math/validation.hpp"

#include <algorithm>
#include <cmath>
#include <functional>
#include <limits>
#include <span>
#include <utility>

namespace {

using wheel::math::detail::ffi_guard;
using wheel::math::detail::is_finite;
using wheel::math::detail::is_non_negative_finite;
using wheel::math::detail::is_positive_finite;
using wheel::math::detail::is_probability_closed;
using wheel::math::detail::NeumaierSum;
using wheel::math::detail::neumaier_sum;
using wheel::math::detail::unsafe_adopt_c_buffer;

// Compile-time ABI layout proofs for blittable .NET [LibraryImport] structs.
static_assert(std::is_standard_layout_v<wheel_effective_quote_t>);
static_assert(std::is_trivially_copyable_v<wheel_effective_quote_t>);
static_assert(std::is_standard_layout_v<wheel_coherence_report_t>);
static_assert(std::is_trivially_copyable_v<wheel_coherence_report_t>);
static_assert(std::is_standard_layout_v<wheel_kelly_config_t>);
static_assert(std::is_trivially_copyable_v<wheel_kelly_config_t>);
static_assert(std::is_standard_layout_v<wheel_kelly_report_t>);
static_assert(std::is_trivially_copyable_v<wheel_kelly_report_t>);

/// @brief Internal fee-adjusted effective bid/ask kernel without FFI wrapper overhead.
[[nodiscard]] wheel_status_t compute_effective_bid_ask(
    double bid,
    double ask,
    double fee_rate,
    wheel_fee_model_t fee_model,
    double& out_bid,
    double& out_ask) noexcept {
    if (!is_probability_closed(bid) || !is_probability_closed(ask)) {
        return WHEEL_ERR_DOMAIN;
    }
    if (bid > ask) {
        return WHEEL_ERR_DOMAIN;
    }
    if (!is_non_negative_finite(fee_rate) || fee_rate >= 1.0) {
        return WHEEL_ERR_DOMAIN;
    }

    switch (fee_model) {
        case WHEEL_FEE_NONE:
            out_bid = bid;
            out_ask = ask;
            return WHEEL_OK;
        case WHEEL_FEE_QUADRATIC_VARIANCE:
            out_bid = std::max(0.0, bid - fee_rate * bid * (1.0 - bid));
            out_ask = ask + fee_rate * ask * (1.0 - ask);
            return WHEEL_OK;
        case WHEEL_FEE_FLAT_NOTIONAL:
            out_bid = std::max(0.0, bid * (1.0 - fee_rate));
            out_ask = ask * (1.0 + fee_rate);
            return WHEEL_OK;
        case WHEEL_FEE_GROSS_WINNINGS: {
            const double denom = 1.0 - fee_rate;
            out_bid = std::max(0.0, 1.0 - (1.0 - bid) / denom);
            out_ask = ask / denom;
            return WHEEL_OK;
        }
        default:
            return WHEEL_ERR_INVALID_ARGUMENT;
    }
}

/// @brief In-place Euclidean projection onto the clamped simplex `{p_i >= eps, sum p_i = 1}`.
[[nodiscard]] wheel_status_t project_simplex_euclidean_in_place(
    std::span<double> buf,
    std::span<double> scratch,
    double eps) noexcept {
    const size_t n = buf.size();
    if (n < 2uz) {
        return WHEEL_ERR_INVALID_ARGUMENT;
    }
    if (scratch.size() < n) {
        return WHEEL_ERR_BUFFER_TOO_SMALL;
    }
    const auto n_dbl = static_cast<double>(n);
    if (!is_non_negative_finite(eps) || n_dbl * eps >= 1.0) {
        return WHEEL_ERR_DOMAIN;
    }

    auto u_sorted = scratch.subspan(0uz, n);
    for (size_t i = 0uz; i < n; ++i) {
        if (!is_finite(buf[i])) {
            return WHEEL_ERR_DOMAIN;
        }
        u_sorted[i] = buf[i] - eps;
    }

    std::ranges::sort(u_sorted, std::ranges::greater{});

    const double target_sum = 1.0 - n_dbl * eps;
    NeumaierSum acc;
    double theta = 0.0;
    for (size_t j = 0uz; j < n; ++j) {
        acc.add(u_sorted[j]);
        const double cand_theta = (acc.total() - target_sum) / static_cast<double>(j + 1uz);
        if (u_sorted[j] - cand_theta > 0.0) {
            theta = cand_theta;
        }
    }

    const double upper = 1.0 - static_cast<double>(n - 1) * eps;
    size_t max_idx = 0;
    double max_val = -std::numeric_limits<double>::infinity();
    for (size_t i = 0; i < n; ++i) {
        const double p = std::max(0.0, buf[i] - eps - theta) + eps;
        buf[i] = std::clamp(p, eps, upper);
        if (buf[i] > max_val) {
            max_val = buf[i];
            max_idx = i;
        }
    }

    const double residual = 1.0 - neumaier_sum(buf);
    buf[max_idx] = std::clamp(buf[max_idx] + residual, eps, upper);
    return WHEEL_OK;
}

/// @brief In-place multiplicative normalization onto the clamped simplex with Euclidean fallback.
[[nodiscard]] wheel_status_t project_simplex_multiplicative_in_place(
    std::span<double> buf,
    std::span<double> scratch,
    double eps) noexcept {
    const size_t n = buf.size();
    if (n < 2uz) {
        return WHEEL_ERR_INVALID_ARGUMENT;
    }
    if (scratch.size() < n) {
        return WHEEL_ERR_BUFFER_TOO_SMALL;
    }
    const auto n_dbl = static_cast<double>(n);
    if (!is_non_negative_finite(eps) || n_dbl * eps >= 1.0) {
        return WHEEL_ERR_DOMAIN;
    }

    const double floor_val = std::max(eps, 0.0);
    NeumaierSum acc;
    for (double& val : buf) {
        if (!is_finite(val)) {
            return WHEEL_ERR_DOMAIN;
        }
        val = std::max(val, floor_val);
        acc.add(val);
    }
    const double total = acc.total();
    if (!is_positive_finite(total)) {
        return WHEEL_ERR_DOMAIN;
    }

    double min_post = std::numeric_limits<double>::infinity();
    size_t max_idx = 0;
    double max_val = -std::numeric_limits<double>::infinity();
    for (size_t i = 0; i < n; ++i) {
        buf[i] /= total;
        if (buf[i] < min_post) {
            min_post = buf[i];
        }
        if (buf[i] > max_val) {
            max_val = buf[i];
            max_idx = i;
        }
    }

    if (eps > 0.0 && min_post < eps) {
        return project_simplex_euclidean_in_place(buf, scratch, eps);
    }

    const double upper = 1.0 - static_cast<double>(n - 1) * eps;
    const double residual = 1.0 - neumaier_sum(buf);
    buf[max_idx] = std::clamp(buf[max_idx] + residual, eps, upper);
    return WHEEL_OK;
}

/// @brief In-place Euclidean projection onto `{ f_i >= 0, sum f_i <= cap }`.
[[nodiscard]] wheel_status_t project_capped_simplex_in_place(
    std::span<double> buf,
    std::span<double> scratch,
    double cap) noexcept {
    const size_t n = buf.size();
    if (n < 2) {
        return WHEEL_ERR_INVALID_ARGUMENT;
    }
    if (scratch.size() < n) {
        return WHEEL_ERR_BUFFER_TOO_SMALL;
    }
    if (!is_non_negative_finite(cap)) {
        return WHEEL_ERR_DOMAIN;
    }
    if (cap == 0.0) {
        std::ranges::fill(buf, 0.0);
        return WHEEL_OK;
    }

    NeumaierSum pos_acc;
    for (const double v : buf) {
        if (!is_finite(v)) {
            return WHEEL_ERR_DOMAIN;
        }
        if (v > 0.0) {
            pos_acc.add(v);
        }
    }
    if (pos_acc.total() <= cap) {
        for (double& v : buf) {
            v = std::max(0.0, v);
        }
        return WHEEL_OK;
    }

    auto u_sorted = scratch.subspan(0uz, n);
    std::ranges::copy(buf, u_sorted.begin());
    std::ranges::sort(u_sorted, std::ranges::greater{});

    NeumaierSum acc;
    double theta = 0.0;
    for (size_t j = 0uz; j < n; ++j) {
        acc.add(u_sorted[j]);
        const double cand_theta = (acc.total() - cap) / static_cast<double>(j + 1uz);
        if (u_sorted[j] - cand_theta > 0.0) {
            theta = cand_theta;
        }
    }
    for (double& v : buf) {
        v = std::max(0.0, v - theta);
    }
    return WHEEL_OK;
}

/// @brief Rationalized Shin (1993) single-outcome probability `p_i(z)` given booksum `Q > 0`.
[[nodiscard]] double shin_single_prob(double q_i, double booksum_q, double z) noexcept {
    const double term = 4.0 * (1.0 - z) * (q_i * q_i) / booksum_q;
    const double rad = std::sqrt(std::max(0.0, z * z + term));
    if (z >= 0.0) {
        const double denom = rad + z;
        if (denom <= 0.0) {
            return 0.0;
        }
        return (2.0 * (q_i * q_i) / booksum_q) / denom;
    }
    return (rad - z) / (2.0 * (1.0 - z));
}

/// @brief Evaluates robust multi-outcome Kelly log-growth objective and gradient.
/// @return `true` if `f` lies strictly inside the feasible log domain; `false` otherwise.
[[nodiscard]] bool evaluate_robust_kelly_obj_grad(
    std::span<const double> f,
    std::span<const double> p_check,
    double p_residual,
    std::span<const double> odds,
    std::span<double> grad_out,
    double& obj_out) noexcept {
    const double total_f = neumaier_sum(f);
    if (total_f >= 1.0 - 1.0e-13) {
        return false;
    }
    const double reserve = 1.0 - total_f;
    NeumaierSum obj_acc;
    NeumaierSum inv_w_acc;

    for (size_t i = 0; i < f.size(); ++i) {
        const double w_i = reserve + f[i] * odds[i];
        if (w_i <= 1.0e-13) {
            return false;
        }
        if (p_check[i] > 0.0) {
            obj_acc.add(p_check[i] * std::log(w_i));
            inv_w_acc.add(p_check[i] / w_i);
        }
    }
    if (p_residual > 0.0) {
        obj_acc.add(p_residual * std::log(reserve));
        inv_w_acc.add(p_residual / reserve);
    }

    const double common_drain = inv_w_acc.total();
    for (size_t i = 0uz; i < f.size(); ++i) {
        const double w_i = reserve + f[i] * odds[i];
        grad_out[i] = (p_check[i] * odds[i]) / w_i - common_drain;
    }

    obj_out = obj_acc.total();
    return true;
}

} // namespace

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_effective_bid_ask(
    double bid,
    double ask,
    double fee_rate,
    wheel_fee_model_t fee_model,
    wheel_effective_quote_t* out_quote) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (out_quote == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        return compute_effective_bid_ask(
            bid, ask, fee_rate, fee_model,
            out_quote->effective_bid, out_quote->effective_ask);
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_extract_implied_probabilities(
    const double* bids,
    const double* asks,
    const double* fee_rates,
    size_t n,
    wheel_fee_model_t fee_model,
    wheel_quote_basis_t basis,
    wheel_overround_method_t method,
    double eps,
    double* out_implied_p,
    double* out_overround,
    double* scratch,
    size_t scratch_len) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (bids == nullptr || asks == nullptr || fee_rates == nullptr ||
            out_implied_p == nullptr || scratch == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (n < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (n > std::numeric_limits<size_t>::max() / 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        const size_t required = 2uz * n;
        if (scratch_len < required) {
            return WHEEL_ERR_BUFFER_TOO_SMALL;
        }
        if (!is_non_negative_finite(eps) || static_cast<double>(n) * eps >= 1.0) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto bids_span = unsafe_adopt_c_buffer(bids, n);
        const auto asks_span = unsafe_adopt_c_buffer(asks, n);
        const auto fees_span = unsafe_adopt_c_buffer(fee_rates, n);
        const auto scratch_span = unsafe_adopt_c_buffer(scratch, required);
        const auto raw_q = scratch_span.subspan(0uz, n);
        const auto proj_scratch = scratch_span.subspan(n, n);
        const auto implied = unsafe_adopt_c_buffer(out_implied_p, n);

        for (size_t i = 0uz; i < n; ++i) {
            double nb = 0.0;
            double na = 0.0;
            const wheel_status_t st = compute_effective_bid_ask(
                bids_span[i], asks_span[i], fees_span[i], fee_model, nb, na);
            if (st != WHEEL_OK) {
                return st;
            }
            double q = 0.0;
            switch (basis) {
                case WHEEL_QUOTE_MID:
                    q = 0.5 * (nb + na);
                    break;
                case WHEEL_QUOTE_EXECUTABLE_ASK:
                    q = na;
                    break;
                case WHEEL_QUOTE_EXECUTABLE_BID:
                    q = nb;
                    break;
                default:
                    return WHEEL_ERR_INVALID_ARGUMENT;
            }
            if (!is_positive_finite(q)) {
                return WHEEL_ERR_DOMAIN;
            }
            raw_q[i] = q;
        }

        const double booksum_q = neumaier_sum(raw_q);
        if (!is_positive_finite(booksum_q)) {
            return WHEEL_ERR_DOMAIN;
        }
        const double overround = booksum_q - 1.0;

        wheel_status_t proj_status = WHEEL_OK;
        switch (method) {
            case WHEEL_OVERROUND_MULTIPLICATIVE:
                std::ranges::copy(raw_q, implied.begin());
                proj_status = project_simplex_multiplicative_in_place(implied, proj_scratch, eps);
                break;

            case WHEEL_OVERROUND_ADDITIVE: {
                const double shift = overround / static_cast<double>(n);
                for (size_t i = 0; i < n; ++i) {
                    const double p = raw_q[i] - shift;
                    if (p <= 0.0) {
                        return WHEEL_ERR_DOMAIN;
                    }
                    implied[i] = p;
                }
                proj_status = project_simplex_euclidean_in_place(implied, proj_scratch, eps);
                break;
            }

            case WHEEL_OVERROUND_POWER: {
                for (const double q : raw_q) {
                    if (q >= 1.0) {
                        return WHEEL_ERR_DOMAIN;
                    }
                }
                const auto sum_pow = [&](double alpha) noexcept -> double {
                    NeumaierSum acc;
                    for (const double q : raw_q) {
                        acc.add(std::pow(q, alpha));
                    }
                    return acc.total() - 1.0;
                };

                double lo = 1.0;
                double hi = 1.0;
                if (overround > 1.0e-15) {
                    while (sum_pow(hi) > 0.0) {
                        hi *= 2.0;
                        if (hi > 1.0e6) {
                            return WHEEL_ERR_NON_CONVERGENT;
                        }
                    }
                } else if (overround < -1.0e-15) {
                    while (sum_pow(lo) < 0.0) {
                        lo *= 0.5;
                        if (lo < 1.0e-9) {
                            return WHEEL_ERR_NON_CONVERGENT;
                        }
                    }
                }

                double alpha = 0.5 * (lo + hi);
                bool converged = std::abs(overround) <= 1.0e-15;
                for (int iter = 0; iter < 100 && !converged; ++iter) {
                    alpha = 0.5 * (lo + hi);
                    const double val = sum_pow(alpha);
                    if (std::abs(val) <= 1.0e-13 || (hi - lo) <= 1.0e-14 * (1.0 + alpha)) {
                        converged = true;
                        break;
                    }
                    if (val > 0.0) {
                        lo = alpha;
                    } else {
                        hi = alpha;
                    }
                }
                if (!converged) {
                    return WHEEL_ERR_NON_CONVERGENT;
                }
                for (size_t i = 0; i < n; ++i) {
                    implied[i] = std::pow(raw_q[i], alpha);
                }
                proj_status = project_simplex_euclidean_in_place(implied, proj_scratch, eps);
                break;
            }

            case WHEEL_OVERROUND_SHIN: {
                for (const double q : raw_q) {
                    if (q >= 1.0) {
                        return WHEEL_ERR_DOMAIN;
                    }
                }
                if (n == 2) {
                    const double shift = 0.5 * overround;
                    for (size_t i = 0; i < 2; ++i) {
                        const double p = raw_q[i] - shift;
                        if (p <= 0.0) {
                            return WHEEL_ERR_DOMAIN;
                        }
                        implied[i] = p;
                    }
                    proj_status = project_simplex_euclidean_in_place(implied, proj_scratch, eps);
                } else {
                    const auto sum_shin = [&](double z) noexcept -> double {
                        NeumaierSum acc;
                        for (const double q : raw_q) {
                            acc.add(shin_single_prob(q, booksum_q, z));
                        }
                        return acc.total() - 1.0;
                    };

                    double lo = 0.0;
                    double hi = 1.0 - 1.0e-15;
                    if (overround < 0.0) {
                        double neg_lo = -0.25;
                        while (sum_shin(neg_lo) < 0.0) {
                            neg_lo *= 2.0;
                            if (neg_lo < -1.0e6) {
                                return WHEEL_ERR_NON_CONVERGENT;
                            }
                        }
                        lo = neg_lo;
                        hi = 0.0;
                    }

                    double z_star = 0.5 * (lo + hi);
                    bool converged = std::abs(overround) <= 1.0e-15;
                    if (converged) {
                        z_star = 0.0;
                    }
                    for (int iter = 0; iter < 100 && !converged; ++iter) {
                        z_star = 0.5 * (lo + hi);
                        const double val = sum_shin(z_star);
                        if (std::abs(val) <= 1.0e-13 || (hi - lo) <= 1.0e-14 * (1.0 + std::abs(z_star))) {
                            converged = true;
                            break;
                        }
                        if (val > 0.0) {
                            lo = z_star;
                        } else {
                            hi = z_star;
                        }
                    }
                    if (!converged) {
                        return WHEEL_ERR_NON_CONVERGENT;
                    }
                    for (size_t i = 0; i < n; ++i) {
                        implied[i] = shin_single_prob(raw_q[i], booksum_q, z_star);
                    }
                    proj_status = project_simplex_euclidean_in_place(implied, proj_scratch, eps);
                }
                break;
            }

            default:
                return WHEEL_ERR_INVALID_ARGUMENT;
        }

        if (proj_status != WHEEL_OK) {
            return proj_status;
        }
        if (out_overround != nullptr) {
            *out_overround = overround;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_extract_cumulative_bracket_probabilities(
    const double* threshold_probs,
    size_t m,
    double eps,
    double* out_bucket_p,
    double* scratch,
    size_t scratch_len) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (threshold_probs == nullptr || out_bucket_p == nullptr || scratch == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (m < 1uz || m == std::numeric_limits<size_t>::max()) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        const size_t n_buckets = m + 1uz;
        if (scratch_len < n_buckets) {
            return WHEEL_ERR_BUFFER_TOO_SMALL;
        }
        const auto thresholds = unsafe_adopt_c_buffer(threshold_probs, m);
        const auto buckets = unsafe_adopt_c_buffer(out_bucket_p, n_buckets);
        const auto scratch_span = unsafe_adopt_c_buffer(scratch, n_buckets);
        for (size_t k = 0uz; k < m; ++k) {
            if (!is_probability_closed(thresholds[k])) {
                return WHEEL_ERR_DOMAIN;
            }
        }

        buckets[0uz] = 1.0 - thresholds[0uz];
        for (size_t k = 1uz; k < m; ++k) {
            buckets[k] = thresholds[k - 1uz] - thresholds[k];
        }
        buckets[m] = thresholds[m - 1uz];

        return project_simplex_euclidean_in_place(buckets, scratch_span, eps);
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_check_coherence(
    const double* bids,
    const double* asks,
    const double* fee_rates,
    size_t n,
    wheel_fee_model_t fee_model,
    wheel_coherence_topology_t topology,
    wheel_coherence_report_t* out_report) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (bids == nullptr || asks == nullptr || fee_rates == nullptr || out_report == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (n < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (topology != WHEEL_TOPOLOGY_MECE_PARTITION &&
            topology != WHEEL_TOPOLOGY_ASCENDING_STRIKES) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto bids_span = unsafe_adopt_c_buffer(bids, n);
        const auto asks_span = unsafe_adopt_c_buffer(asks, n);
        const auto fees_span = unsafe_adopt_c_buffer(fee_rates, n);

        NeumaierSum ask_acc;
        NeumaierSum bid_acc;
        double min_spread = std::numeric_limits<double>::infinity();

        uint32_t monotonicity_violations = 0;
        double max_monotonicity_arb = 0.0;
        uint32_t best_low_strike_idx = 0;
        uint32_t best_high_strike_idx = 0;
        double min_prev_ask = std::numeric_limits<double>::infinity();
        uint32_t min_prev_idx = 0;
        double prev_adj_ask = std::numeric_limits<double>::infinity();

        for (size_t i = 0uz; i < n; ++i) {
            double nb = 0.0;
            double na = 0.0;
            const wheel_status_t st = compute_effective_bid_ask(
                bids_span[i], asks_span[i], fees_span[i], fee_model, nb, na);
            if (st != WHEEL_OK) {
                return st;
            }
            bid_acc.add(nb);
            ask_acc.add(na);

            const double spread = std::max(0.0, na - nb);
            if (spread < min_spread) {
                min_spread = spread;
            }

            if (topology == WHEEL_TOPOLOGY_ASCENDING_STRIKES) {
                if (i > 0) {
                    if (nb > prev_adj_ask) {
                        ++monotonicity_violations;
                    }
                    const double arb = nb - min_prev_ask;
                    if (arb > max_monotonicity_arb) {
                        max_monotonicity_arb = arb;
                        best_low_strike_idx = min_prev_idx;
                        best_high_strike_idx = static_cast<uint32_t>(i);
                    }
                }
                if (na < min_prev_ask) {
                    min_prev_ask = na;
                    min_prev_idx = static_cast<uint32_t>(i);
                }
                prev_adj_ask = na;
            }
        }

        const double sum_net_ask = ask_acc.total();
        const double sum_net_bid = bid_acc.total();

        double long_partition_arb = 0.0;
        double short_partition_arb = 0.0;
        double max_negrisk_savings = 0.0;
        uint32_t optimal_negrisk_legs = 0;

        if (topology == WHEEL_TOPOLOGY_MECE_PARTITION) {
            long_partition_arb = std::max(0.0, 1.0 - sum_net_ask);
            short_partition_arb = std::max(0.0, sum_net_bid - 1.0);
            const double single_leg_savings = std::max(0.0, sum_net_ask - 1.0 - min_spread);
            if (short_partition_arb >= single_leg_savings && short_partition_arb > 0.0) {
                max_negrisk_savings = short_partition_arb;
                optimal_negrisk_legs = static_cast<uint32_t>(n);
            } else if (single_leg_savings > 0.0) {
                max_negrisk_savings = single_leg_savings;
                optimal_negrisk_legs = 1;
            }
        }

        *out_report = wheel_coherence_report_t{
            .sum_net_ask = sum_net_ask,
            .sum_net_bid = sum_net_bid,
            .long_partition_arb = long_partition_arb,
            .short_partition_arb = short_partition_arb,
            .max_negrisk_synthetic_savings = max_negrisk_savings,
            .max_monotonicity_arb = max_monotonicity_arb,
            .optimal_negrisk_no_legs = optimal_negrisk_legs,
            .monotonicity_violations = monotonicity_violations,
            .best_low_strike_idx = best_low_strike_idx,
            .best_high_strike_idx = best_high_strike_idx,
        };
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_discounted_break_even_probability(
    double ask,
    double fee_rate,
    wheel_fee_model_t fee_model,
    double risk_free_rate,
    double venue_collateral_apy,
    double horizon_years,
    double* out_prob) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(risk_free_rate) || !is_finite(venue_collateral_apy) ||
            !is_non_negative_finite(horizon_years)) {
            return WHEEL_ERR_DOMAIN;
        }
        double unused_bid = 0.0;
        double net_ask = 0.0;
        const wheel_status_t st = compute_effective_bid_ask(
            ask, ask, fee_rate, fee_model, unused_bid, net_ask);
        if (st != WHEEL_OK) {
            return st;
        }
        const double spread_rate = std::max(0.0, risk_free_rate - venue_collateral_apy);
        const double result = net_ask * std::exp(spread_rate * horizon_years);
        if (!is_finite(result)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }
        *out_prob = result;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_baker_mchale_shrinkage(
    double posterior_mean,
    double posterior_var,
    double net_ask,
    double* out_shrinkage) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (out_shrinkage == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_probability_closed(posterior_mean) || !is_positive_finite(net_ask) ||
            !is_non_negative_finite(posterior_var)) {
            return WHEEL_ERR_DOMAIN;
        }
        const double edge = posterior_mean - net_ask;
        if (edge <= 0.0) {
            *out_shrinkage = 0.0;
            return WHEEL_OK;
        }
        const double edge_sq = edge * edge;
        const double denom = edge_sq + posterior_var;
        *out_shrinkage = (denom <= 0.0) ? 0.0 : (edge_sq / denom);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_smoczynski_tomkins_exact_kelly(
    const double* posterior_p,
    const double* net_ask,
    size_t n,
    double* out_kelly,
    double* out_reserve_rate,
    double* scratch,
    size_t scratch_len) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (posterior_p == nullptr || net_ask == nullptr || out_kelly == nullptr || scratch == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (n < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (scratch_len < n) {
            return WHEEL_ERR_BUFFER_TOO_SMALL;
        }

        const auto post_span = unsafe_adopt_c_buffer(posterior_p, n);
        const auto ask_span = unsafe_adopt_c_buffer(net_ask, n);
        const auto kelly_span = unsafe_adopt_c_buffer(out_kelly, n);
        const auto in_active = unsafe_adopt_c_buffer(scratch, n);

        const double sum_ask = neumaier_sum(ask_span);
        if (!is_finite(sum_ask) || sum_ask <= 1.0) {
            return WHEEL_ERR_DOMAIN;
        }

        std::ranges::fill(in_active, 0.0);
        std::ranges::fill(kelly_span, 0.0);

        double sum_p_s = 0.0;
        double sum_a_s = 0.0;
        double reserve_rate = 1.0;

        for (size_t step = 0uz; step < n; ++step) {
            size_t best_idx = n;
            double best_rev = reserve_rate;
            for (size_t i = 0uz; i < n; ++i) {
                if (in_active[i] > 0.5) {
                    continue;
                }
                const double p = post_span[i];
                const double a = ask_span[i];
                if (!is_non_negative_finite(p) || !is_positive_finite(a)) {
                    return WHEEL_ERR_DOMAIN;
                }
                const double rev = p / a;
                if (rev > best_rev) {
                    best_rev = rev;
                    best_idx = i;
                }
            }

            if (best_idx < n) {
                in_active[best_idx] = 1.0;
                sum_p_s += post_span[best_idx];
                sum_a_s += ask_span[best_idx];
                if (sum_a_s >= 1.0 - 1.0e-14) {
                    break;
                }
                reserve_rate = std::max(0.0, 1.0 - sum_p_s) / (1.0 - sum_a_s);
            } else {
                break;
            }
        }

        for (size_t i = 0uz; i < n; ++i) {
            if (in_active[i] > 0.5) {
                kelly_span[i] = std::max(0.0, post_span[i] - reserve_rate * ask_span[i]);
            }
        }
        if (out_reserve_rate != nullptr) {
            *out_reserve_rate = reserve_rate;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_optimize_multi_outcome_kelly(
    const double* bids,
    const double* asks,
    const double* fee_rates,
    const double* posterior_p,
    const double* posterior_var,
    size_t n,
    wheel_fee_model_t fee_model,
    const wheel_kelly_config_t* config,
    double* out_kelly,
    double* out_ev_per_dollar,
    double* out_penalized_edge,
    wheel_kelly_report_t* out_report,
    double* scratch,
    size_t scratch_len) WHEEL_NOEXCEPT {
    return ffi_guard([&]() -> wheel_status_t {
        if (bids == nullptr || asks == nullptr || fee_rates == nullptr ||
            posterior_p == nullptr || posterior_var == nullptr || config == nullptr ||
            out_kelly == nullptr || out_ev_per_dollar == nullptr ||
            out_penalized_edge == nullptr || out_report == nullptr || scratch == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (n < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (n > std::numeric_limits<size_t>::max() / 7uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        const size_t required = 7uz * n;
        if (scratch_len < required) {
            return WHEEL_ERR_BUFFER_TOO_SMALL;
        }
        if (!is_non_negative_finite(config->uncertainty_aversion) ||
            !is_positive_finite(config->kelly_fraction) || config->kelly_fraction > 1.0 ||
            !is_positive_finite(config->f_max) || config->f_max >= 1.0 ||
            !is_positive_finite(config->tol) || config->max_iter == 0) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto bids_span = unsafe_adopt_c_buffer(bids, n);
        const auto asks_span = unsafe_adopt_c_buffer(asks, n);
        const auto fees_span = unsafe_adopt_c_buffer(fee_rates, n);
        const auto post_p_span = unsafe_adopt_c_buffer(posterior_p, n);
        const auto post_var_span = unsafe_adopt_c_buffer(posterior_var, n);
        const auto kelly_span = unsafe_adopt_c_buffer(out_kelly, n);
        const auto ev_span = unsafe_adopt_c_buffer(out_ev_per_dollar, n);
        const auto edge_span = unsafe_adopt_c_buffer(out_penalized_edge, n);
        const auto scratch_span = unsafe_adopt_c_buffer(scratch, required);

        const auto odds = scratch_span.subspan(0uz * n, n);
        const auto p_check = scratch_span.subspan(1uz * n, n);
        const auto f_curr = scratch_span.subspan(2uz * n, n);
        const auto grad_curr = scratch_span.subspan(3uz * n, n);
        const auto f_cand = scratch_span.subspan(4uz * n, n);
        const auto grad_cand = scratch_span.subspan(5uz * n, n);
        const auto proj_scratch = scratch_span.subspan(6uz * n, n);

        NeumaierSum p_check_acc;
        for (size_t i = 0uz; i < n; ++i) {
            const double mu = post_p_span[i];
            const double var = post_var_span[i];
            if (!is_probability_closed(mu) || !is_non_negative_finite(var)) {
                return WHEEL_ERR_DOMAIN;
            }
            double unused_bid = 0.0;
            double net_ask = 0.0;
            const wheel_status_t st = compute_effective_bid_ask(
                bids_span[i], asks_span[i], fees_span[i], fee_model, unused_bid, net_ask);
            if (st != WHEEL_OK) {
                return st;
            }
            if (!is_positive_finite(net_ask)) {
                return WHEEL_ERR_DOMAIN;
            }
            odds[i] = 1.0 / net_ask;
            ev_span[i] = mu * odds[i] - 1.0;

            const double sigma = std::sqrt(var);
            const double pc = std::max(0.0, mu - config->uncertainty_aversion * sigma);
            p_check[i] = pc;
            p_check_acc.add(pc);
            edge_span[i] = pc - net_ask;
        }

        const double p_residual = std::max(0.0, 1.0 - p_check_acc.total());
        const double eff_cap = std::min(config->f_max / config->kelly_fraction, 0.999);

        std::ranges::fill(f_curr, 0.0);
        double obj_curr = 0.0;
        if (!evaluate_robust_kelly_obj_grad(f_curr, p_check, p_residual, odds, grad_curr, obj_curr)) {
            return WHEEL_ERR_DOMAIN;
        }

        bool any_positive_grad = false;
        for (const double g : grad_curr) {
            if (g > 0.0) {
                any_positive_grad = true;
                break;
            }
        }
        if (!any_positive_grad) {
            std::ranges::fill(kelly_span, 0.0);
            *out_report = wheel_kelly_report_t{
                .total_allocated_fraction = 0.0,
                .expected_robust_log_growth = 0.0,
                .expected_mean_log_growth = 0.0,
                .iterations = 0,
                .reserved = 0,
            };
            return WHEEL_OK;
        }

        double step = 0.25;
        uint32_t iter_used = 0;

        for (uint32_t it = 1; it <= config->max_iter; ++it) {
            iter_used = it;
            double alpha = step;
            bool accepted = false;
            double obj_next = obj_curr;

            for (int ls = 0; ls < 50; ++ls) {
                for (size_t i = 0uz; i < n; ++i) {
                    f_cand[i] = f_curr[i] + alpha * grad_curr[i];
                }
                const wheel_status_t pst = project_capped_simplex_in_place(f_cand, proj_scratch, eff_cap);
                if (pst != WHEEL_OK) {
                    return pst;
                }

                NeumaierSum dir_acc;
                for (size_t i = 0uz; i < n; ++i) {
                    dir_acc.add(grad_curr[i] * (f_cand[i] - f_curr[i]));
                }
                const double dir_deriv = dir_acc.total();

                double cand_val = 0.0;
                if (evaluate_robust_kelly_obj_grad(f_cand, p_check, p_residual, odds, grad_cand, cand_val) &&
                    cand_val >= obj_curr + 1.0e-4 * dir_deriv) {
                    obj_next = cand_val;
                    accepted = true;
                    break;
                }
                alpha *= 0.5;
            }

            if (!accepted) {
                break;
            }

            NeumaierSum ss_acc;
            NeumaierSum sy_acc;
            NeumaierSum yy_acc;
            for (size_t i = 0uz; i < n; ++i) {
                if (f_cand[i] > 1.0e-15 || grad_cand[i] > 0.0) {
                    const double s_i = f_cand[i] - f_curr[i];
                    const double y_i = grad_curr[i] - grad_cand[i];
                    ss_acc.add(s_i * s_i);
                    sy_acc.add(s_i * y_i);
                    yy_acc.add(y_i * y_i);
                }
            }

            std::ranges::copy(f_cand, f_curr.begin());
            std::ranges::copy(grad_cand, grad_curr.begin());
            obj_curr = obj_next;

            constexpr double kAlphaRef = 0.1;
            for (size_t i = 0uz; i < n; ++i) {
                f_cand[i] = f_curr[i] + kAlphaRef * grad_curr[i];
            }
            const wheel_status_t kkt_pst = project_capped_simplex_in_place(f_cand, proj_scratch, eff_cap);
            if (kkt_pst != WHEEL_OK) {
                return kkt_pst;
            }
            double max_kkt_res = 0.0;
            for (size_t i = 0uz; i < n; ++i) {
                const double res = std::abs(f_cand[i] - f_curr[i]) / kAlphaRef;
                if (res > max_kkt_res) {
                    max_kkt_res = res;
                }
            }
            if (max_kkt_res <= config->tol) {
                break;
            }

            const double sy = sy_acc.total();
            const double yy = yy_acc.total();
            if (sy > 1.0e-18 && yy > 1.0e-18) {
                const double bb = (it % 2 == 1) ? (ss_acc.total() / sy) : (sy / yy);
                step = std::clamp(bb, 1.0e-5, 10.0);
            } else {
                step = std::min(alpha * 1.5, 1.0);
            }
        }

        for (size_t i = 0uz; i < n; ++i) {
            kelly_span[i] = config->kelly_fraction * f_curr[i];
        }
        const wheel_status_t final_pst = project_capped_simplex_in_place(kelly_span, proj_scratch, config->f_max);
        if (final_pst != WHEEL_OK) {
            return final_pst;
        }

        // Independent post-solve hard-feasibility audit (`0 <= f_i`, `sum f_i <= f_max`).
        const double total_alloc = neumaier_sum(kelly_span);
        if (!is_finite(total_alloc) || total_alloc > config->f_max + 1.0e-12) {
            return WHEEL_ERR_NON_CONVERGENT;
        }
        for (const double f_val : kelly_span) {
            if (!is_non_negative_finite(f_val)) {
                return WHEEL_ERR_NON_CONVERGENT;
            }
        }

        double robust_growth = 0.0;
        if (!evaluate_robust_kelly_obj_grad(kelly_span, p_check, p_residual, odds, grad_cand, robust_growth)) {
            robust_growth = 0.0;
        }

        NeumaierSum mean_growth_acc;
        const double reserve_final = 1.0 - total_alloc;
        for (size_t i = 0uz; i < n; ++i) {
            const double w_i = reserve_final + kelly_span[i] * odds[i];
            if (post_p_span[i] > 0.0 && w_i > 0.0) {
                mean_growth_acc.add(post_p_span[i] * std::log(w_i));
            }
        }

        *out_report = wheel_kelly_report_t{
            .total_allocated_fraction = total_alloc,
            .expected_robust_log_growth = robust_growth,
            .expected_mean_log_growth = mean_growth_acc.total(),
            .iterations = iter_used,
            .reserved = 0,
        };
        return WHEEL_OK;
    });
}

} /* extern "C" */
