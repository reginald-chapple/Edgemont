/**
 * @file elections.cpp
 * @brief Implementation of PDF Sections 2.2 & 3.3 election models: MNL/Conditional Logit,
 *        Dirichlet-Multinomial conjugate polling, exact 1D Beta plurality quadrature,
 *        and correlated MVN / Multivariate Student-t multi-race simulation.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/elections.h"
#include "wheel_math/validation.hpp"

#include <boost/math/distributions/beta.hpp>
#include <boost/math/quadrature/gauss_kronrod.hpp>
#include <boost/math/special_functions/beta.hpp>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <numbers>
#include <span>
#include <vector>

namespace wheel::math::detail {

static_assert(std::is_standard_layout_v<wheel_dirichlet_poll_summary_t>,
              "wheel_dirichlet_poll_summary_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_dirichlet_poll_summary_t>,
              "wheel_dirichlet_poll_summary_t must be trivially copyable for C ABI interop");
static_assert(std::is_standard_layout_v<wheel_multi_race_sim_result_t>,
              "wheel_multi_race_sim_result_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_multi_race_sim_result_t>,
              "wheel_multi_race_sim_result_t must be trivially copyable for C ABI interop");

namespace {

inline constexpr std::uint64_t kMinSimSamples = 100ULL;
inline constexpr std::uint64_t kMaxSimSamples = 2'000'000ULL;
inline constexpr std::size_t kMaxElectionStates = 512UZ;

/**
 * @brief Local per-call deterministic xoshiro256** PRNG seeded via SplitMix64.
 *
 * Holds zero global mutable state so concurrent ASP.NET Core calls are 100% thread-safe.
 */
class Xoshiro256StarStar {
  public:
    explicit Xoshiro256StarStar(std::uint64_t seed) noexcept {
        std::uint64_t z = seed;
        for (std::uint64_t& s : state_) {
            z += 0x9e3779b97f4a7c15ULL;
            std::uint64_t x = z;
            x = (x ^ (x >> 30U)) * 0xbf58476d1ce4e5b9ULL;
            x = (x ^ (x >> 27U)) * 0x94d049bb133111ebULL;
            s = x ^ (x >> 31U);
        }
        if ((state_[0] | state_[1] | state_[2] | state_[3]) == 0ULL) {
            state_[0] = 0x9e3779b97f4a7c15ULL;
        }
    }

    [[nodiscard]] std::uint64_t next_u64() noexcept {
        const std::uint64_t result = std::rotl(state_[1] * 5ULL, 7) * 9ULL;
        const std::uint64_t t = state_[1] << 17U;
        state_[2] ^= state_[0];
        state_[3] ^= state_[1];
        state_[1] ^= state_[2];
        state_[0] ^= state_[3];
        state_[2] ^= t;
        state_[3] = std::rotl(state_[3], 45);
        return result;
    }

    /**
     * @brief Uniform double in (0, 1) strictly avoiding exact 0.0 and 1.0.
     */
    [[nodiscard]] double next_uniform_open() noexcept {
        // 53 bits of mantissa shifted by 0.5 ULP to stay strictly inside (0, 1).
        const double u = static_cast<double>(next_u64() >> 11U) + 0.5;
        return u * (1.0 / 9007199254740992.0);
    }

    /**
     * @brief Standard normal N(0, 1) draw via Box-Muller with cached spare.
     */
    [[nodiscard]] double next_normal() noexcept {
        if (has_spare_) {
            has_spare_ = false;
            return spare_;
        }
        const double u1 = next_uniform_open();
        const double u2 = next_uniform_open();
        const double r = std::sqrt(-2.0 * std::log(u1));
        const double theta = (2.0 * std::numbers::pi) * u2;
        spare_ = r * std::sin(theta);
        has_spare_ = true;
        return r * std::cos(theta);
    }

    /**
     * @brief Gamma(shape, scale = 1) draw via Marsaglia & Tsang (2000) rejection method.
     */
    [[nodiscard]] double next_gamma(double shape) noexcept {
        if (shape < 1.0) {
            const double u = next_uniform_open();
            return next_gamma(shape + 1.0) * std::pow(u, 1.0 / shape);
        }

        const double d = shape - (1.0 / 3.0);
        const double c = 1.0 / std::sqrt(9.0 * d);
        for (;;) {
            const double x = next_normal();
            const double v_base = 1.0 + c * x;
            if (v_base <= 0.0) {
                continue;
            }
            const double v = v_base * v_base * v_base;
            const double u = next_uniform_open();
            const double x2 = x * x;
            if (u < 1.0 - 0.0331 * x2 * x2) {
                return d * v;
            }
            if (std::log(u) < 0.5 * x2 + d * (1.0 - v + std::log(v))) {
                return d * v;
            }
        }
    }

  private:
    std::array<std::uint64_t, 4> state_{};
    double spare_{0.0};
    bool has_spare_{false};
};

/**
 * @brief Exact 3-candidate Dirichlet plurality win probability for candidate `i`
 *        via 1D conditional Beta Gauss-Kronrod quadrature (PDF Section 2.2 p. 16 & Section 3.3 pp. 40-41).
 *
 * Formula:
 *   p_i = integral_{1/3}^{1/2} f_Beta(x; a_i, a_j + a_k)
 *         * [ I_{x/(1-x)}(a_j, a_k) - I_{(1-2x)/(1-x)}(a_j, a_k) ] dx
 *         + [ 1 - I_{0.5}(a_i, a_j + a_k) ]
 */
[[nodiscard]] double dirichlet_plurality_3way_single(double a_i, double a_j, double a_k) {
    const double b_other = a_j + a_k;
    const boost::math::beta_distribution<double> marginal_i(a_i, b_other);

    // Majority region: theta_i > 0.5 guarantees plurality win regardless of opponent split.
    const double majority_prob = 1.0 - boost::math::ibeta(a_i, b_other, 0.5);

    // Plurality-without-majority region: x in (1/3, 1/2), where both opponents must be < x.
    const auto integrand = [&](double x) -> double {
        const double one_minus_x = 1.0 - x;
        const double upper_u = std::clamp(x / one_minus_x, 0.0, 1.0);
        const double lower_u = std::clamp((1.0 - 2.0 * x) / one_minus_x, 0.0, 1.0);
        if (upper_u <= lower_u) {
            return 0.0;
        }
        const double cond_prob = boost::math::ibeta(a_j, a_k, upper_u) - boost::math::ibeta(a_j, a_k, lower_u);
        return boost::math::pdf(marginal_i, x) * cond_prob;
    };

    const double plurality_band = boost::math::quadrature::gauss_kronrod<double, 61>::integrate(
        integrand, 1.0 / 3.0, 0.5, 5U, 1e-12);

    return std::clamp(majority_prob + plurality_band, 0.0, 1.0);
}

/**
 * @brief Computes lower-triangular Cholesky factor L of symmetric positive-definite S x S matrix A.
 *
 * @param a_flat Row-major S x S matrix.
 * @param s      Dimension S >= 1.
 * @param out_l  Row-major S x S lower-triangular factor L such that L * L^T == A.
 * @return `true` if A is symmetric positive definite; `false` otherwise.
 */
[[nodiscard]] bool cholesky_decompose(std::span<const double> a_flat, std::size_t s, std::vector<double>& out_l) {
    // Verify symmetry within tight numerical tolerance.
    for (std::size_t i = 0UZ; i < s; ++i) {
        for (std::size_t j = i + 1UZ; j < s; ++j) {
            const double a_ij = a_flat[i * s + j];
            const double a_ji = a_flat[j * s + i];
            if (!is_finite(a_ij) || !is_finite(a_ji) || std::abs(a_ij - a_ji) > 1e-9 * (1.0 + std::abs(a_ij))) {
                return false;
            }
        }
        if (!is_finite(a_flat[i * s + i])) {
            return false;
        }
    }

    out_l.assign(s * s, 0.0);
    for (std::size_t i = 0UZ; i < s; ++i) {
        for (std::size_t j = 0UZ; j <= i; ++j) {
            double sum = 0.0;
            for (std::size_t k = 0UZ; k < j; ++k) {
                sum += out_l[i * s + k] * out_l[j * s + k];
            }
            if (i == j) {
                const double diag = a_flat[i * s + i] - sum;
                if (diag <= 0.0 || !std::isfinite(diag)) {
                    return false;
                }
                out_l[i * s + j] = std::sqrt(diag);
            } else {
                out_l[i * s + j] = (a_flat[i * s + j] - sum) / out_l[j * s + j];
            }
        }
    }
    return true;
}

} // namespace

} // namespace wheel::math::detail

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_mnl_aggregate_shares(
    const double* utilities_flat,
    const double* voter_weights,
    size_t num_voters,
    size_t num_candidates,
    double* out_shares) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (utilities_flat == nullptr || voter_weights == nullptr || out_shares == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_voters < 1uz || num_candidates < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (num_voters > (std::numeric_limits<std::size_t>::max() / num_candidates)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto v = unsafe_adopt_c_buffer(utilities_flat, num_voters * num_candidates);
        const auto w = unsafe_adopt_c_buffer(voter_weights, num_voters);
        const auto shares = unsafe_adopt_c_buffer(out_shares, num_candidates);

        double weight_sum = 0.0;
        for (const double wi : w) {
            if (!is_positive_finite(wi)) {
                return WHEEL_ERR_DOMAIN;
            }
            weight_sum += wi;
        }
        if (!is_positive_finite(weight_sum)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }

        std::ranges::fill(shares, 0.0);
        std::vector<double> row_probs(num_candidates);

        for (std::size_t i = 0UZ; i < num_voters; ++i) {
            const auto row = v.subspan(i * num_candidates, num_candidates);
            double max_v = row[0UZ];
            for (std::size_t j = 0UZ; j < num_candidates; ++j) {
                if (!is_finite(row[j])) {
                    return WHEEL_ERR_INVALID_ARGUMENT;
                }
                if (row[j] > max_v) {
                    max_v = row[j];
                }
            }

            double denom = 0.0;
            for (std::size_t j = 0UZ; j < num_candidates; ++j) {
                row_probs[j] = std::exp(row[j] - max_v);
                denom += row_probs[j];
            }

            const double norm_w = w[i] / weight_sum;
            for (std::size_t j = 0UZ; j < num_candidates; ++j) {
                shares[j] += norm_w * (row_probs[j] / denom);
            }
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_kish_design_effect(
    const double* weights,
    size_t count,
    double* out_deff_k) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (weights == nullptr || out_deff_k == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 1uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto w = unsafe_adopt_c_buffer(weights, count);
        double max_w = 0.0;
        for (const double wi : w) {
            if (!is_positive_finite(wi)) {
                return WHEEL_ERR_DOMAIN;
            }
            if (wi > max_w) {
                max_w = wi;
            }
        }

        // Normalize by max_w to prevent overflow in sum(w_i^2).
        double sum_scaled = 0.0;
        double sum_sq_scaled = 0.0;
        for (const double wi : w) {
            const double s = wi / max_w;
            sum_scaled += s;
            sum_sq_scaled += s * s;
        }

        const double deff = (static_cast<double>(count) * sum_sq_scaled) / (sum_scaled * sum_scaled);
        *out_deff_k = std::max(1.0, deff);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dirichlet_poll_posterior(
    const double* prior_alphas,
    const double* poll_shares,
    size_t num_candidates,
    double raw_sample_size,
    double weight_cv,
    double cluster_and_ns_multiplier,
    wheel_dirichlet_poll_summary_t* out_summary,
    double* out_posterior_alphas,
    double* out_expected_shares,
    double* out_marginal_sds) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (prior_alphas == nullptr || poll_shares == nullptr || out_summary == nullptr ||
            out_posterior_alphas == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_candidates < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(raw_sample_size) || !is_non_negative_finite(weight_cv) ||
            !is_finite(cluster_and_ns_multiplier) || cluster_and_ns_multiplier < 1.0) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto a0 = unsafe_adopt_c_buffer(prior_alphas, num_candidates);
        const auto s_hat = unsafe_adopt_c_buffer(poll_shares, num_candidates);
        const auto a_post = unsafe_adopt_c_buffer(out_posterior_alphas, num_candidates);

        double share_sum = 0.0;
        for (std::size_t j = 0UZ; j < num_candidates; ++j) {
            if (!is_positive_finite(a0[j]) || !is_non_negative_finite(s_hat[j])) {
                return WHEEL_ERR_DOMAIN;
            }
            share_sum += s_hat[j];
        }
        if (std::abs(share_sum - 1.0) > 1e-6) {
            return WHEEL_ERR_DOMAIN;
        }

        const double deff_k = 1.0 + weight_cv * weight_cv;
        const double d_tot = deff_k * cluster_and_ns_multiplier;
        const double n_eff = raw_sample_size / d_tot;

        double alpha_sum = 0.0;
        for (std::size_t j = 0UZ; j < num_candidates; ++j) {
            const double y_j = n_eff * (s_hat[j] / share_sum);
            a_post[j] = a0[j] + y_j;
            alpha_sum += a_post[j];
        }

        out_summary->deff_kish = deff_k;
        out_summary->total_variance_divisor = d_tot;
        out_summary->effective_sample_size = n_eff;
        out_summary->posterior_alpha_sum = alpha_sum;

        if (out_expected_shares != nullptr) {
            const auto exp_shares = unsafe_adopt_c_buffer(out_expected_shares, num_candidates);
            for (std::size_t j = 0uz; j < num_candidates; ++j) {
                exp_shares[j] = a_post[j] / alpha_sum;
            }
        }
        if (out_marginal_sds != nullptr) {
            const auto sds = unsafe_adopt_c_buffer(out_marginal_sds, num_candidates);
            const double denom = alpha_sum * alpha_sum * (alpha_sum + 1.0);
            for (std::size_t j = 0uz; j < num_candidates; ++j) {
                const double var = (a_post[j] * (alpha_sum - a_post[j])) / denom;
                sds[j] = std::sqrt(std::max(0.0, var));
            }
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dirichlet_plurality_win_probs(
    const double* alphas,
    size_t num_candidates,
    uint64_t mc_samples,
    uint64_t seed,
    double* out_win_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (alphas == nullptr || out_win_probs == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_candidates < 2uz) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const auto a = unsafe_adopt_c_buffer(alphas, num_candidates);
        const auto out = unsafe_adopt_c_buffer(out_win_probs, num_candidates);
        for (const double aj : a) {
            if (!is_positive_finite(aj)) {
                return WHEEL_ERR_DOMAIN;
            }
        }

        if (num_candidates == 2UZ) {
            const double p0 = 1.0 - boost::math::ibeta(a[0UZ], a[1UZ], 0.5);
            out[0UZ] = p0;
            out[1UZ] = 1.0 - p0;
            return WHEEL_OK;
        }

        if (num_candidates == 3UZ) {
            const double p0 = dirichlet_plurality_3way_single(a[0UZ], a[1UZ], a[2UZ]);
            const double p1 = dirichlet_plurality_3way_single(a[1UZ], a[0UZ], a[2UZ]);
            const double p2 = dirichlet_plurality_3way_single(a[2UZ], a[0UZ], a[1UZ]);
            const double sum = p0 + p1 + p2;
            out[0UZ] = p0 / sum;
            out[1UZ] = p1 / sum;
            out[2UZ] = p2 / sum;
            return WHEEL_OK;
        }

        // n > 3: deterministic seeded Gamma-Dirichlet simulation.
        if (mc_samples < kMinSimSamples || mc_samples > kMaxSimSamples) {
            return WHEEL_ERR_DOMAIN;
        }

        Xoshiro256StarStar rng(seed);
        std::vector<std::uint64_t> wins(num_candidates, 0ULL);

        for (std::uint64_t s = 0ULL; s < mc_samples; ++s) {
            std::size_t best_idx = 0UZ;
            double best_val = -1.0;
            for (std::size_t j = 0UZ; j < num_candidates; ++j) {
                // Scaling Gamma(a_j, 1) by common sum does not alter argmax!
                const double g = rng.next_gamma(a[j]);
                if (g > best_val) {
                    best_val = g;
                    best_idx = j;
                }
            }
            ++wins[best_idx];
        }

        const double inv_n = 1.0 / static_cast<double>(mc_samples);
        for (std::size_t j = 0UZ; j < num_candidates; ++j) {
            out[j] = static_cast<double>(wins[j]) * inv_n;
        }
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_simulate_correlated_election(
    const double* state_logit_means,
    const double* scale_matrix_flat,
    const double* electoral_weights,
    size_t num_states,
    double majority_threshold,
    double student_t_df,
    uint64_t num_simulations,
    uint64_t seed,
    wheel_multi_race_sim_result_t* out_result,
    double* out_state_win_probs) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (state_logit_means == nullptr || scale_matrix_flat == nullptr || electoral_weights == nullptr ||
            out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (num_states < 1uz || num_states > kMaxElectionStates) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(majority_threshold) || !is_non_negative_finite(student_t_df)) {
            return WHEEL_ERR_DOMAIN;
        }
        if (num_simulations < kMinSimSamples || num_simulations > kMaxSimSamples) {
            return WHEEL_ERR_DOMAIN;
        }

        const auto mu = unsafe_adopt_c_buffer(state_logit_means, num_states);
        const auto sigma0 = unsafe_adopt_c_buffer(scale_matrix_flat, num_states * num_states);
        const auto weights = unsafe_adopt_c_buffer(electoral_weights, num_states);

        for (std::size_t s = 0UZ; s < num_states; ++s) {
            if (!is_finite(mu[s]) || !is_positive_finite(weights[s])) {
                return WHEEL_ERR_DOMAIN;
            }
        }

        std::vector<double> chol_l;
        if (!cholesky_decompose(sigma0, num_states, chol_l)) {
            return WHEEL_ERR_NOT_POSITIVE_DEFINITE;
        }

        Xoshiro256StarStar rng(seed);
        std::vector<double> z(num_states);
        std::vector<std::uint64_t> state_wins(num_states, 0ULL);

        std::uint64_t majority_wins = 0ULL;
        double ev_mean = 0.0;
        double ev_m2 = 0.0;
        const bool use_student_t = (student_t_df > 0.0);

        for (std::uint64_t sim = 0ULL; sim < num_simulations; ++sim) {
            for (std::size_t s = 0UZ; s < num_states; ++s) {
                z[s] = rng.next_normal();
            }

            // Shared chi-square scale divisor W ~ chi^2_nu = 2 * Gamma(nu/2, 1) -> sqrt(W / nu).
            double scale_factor = 1.0;
            if (use_student_t) {
                const double w_chi2 = 2.0 * rng.next_gamma(0.5 * student_t_df);
                scale_factor = 1.0 / std::sqrt(w_chi2 / student_t_df);
            }

            double ev_total = 0.0;
            for (std::size_t i = 0UZ; i < num_states; ++i) {
                double xi_i = 0.0;
                const std::size_t row_off = i * num_states;
                for (std::size_t j = 0UZ; j <= i; ++j) {
                    xi_i += chol_l[row_off + j] * z[j];
                }
                const double logit_share = mu[i] + xi_i * scale_factor;
                if (logit_share > 0.0) {
                    ev_total += weights[i];
                    ++state_wins[i];
                }
            }

            if (ev_total >= majority_threshold) {
                ++majority_wins;
            }

            // Welford online mean & variance update.
            const auto count_d = static_cast<double>(sim + 1ULL);
            const double delta = ev_total - ev_mean;
            ev_mean += delta / count_d;
            const double delta2 = ev_total - ev_mean;
            ev_m2 += delta * delta2;
        }

        const auto n_d = static_cast<double>(num_simulations);
        const double p_maj = static_cast<double>(majority_wins) / n_d;
        const double ev_sd = std::sqrt(ev_m2 / (n_d - 1.0));
        const double mc_se = std::sqrt((p_maj * (1.0 - p_maj)) / n_d);

        out_result->majority_win_prob = p_maj;
        out_result->expected_electoral_votes = ev_mean;
        out_result->stddev_electoral_votes = ev_sd;
        out_result->mc_standard_error = mc_se;

        if (out_state_win_probs != nullptr) {
            const auto state_probs = unsafe_adopt_c_buffer(out_state_win_probs, num_states);
            for (std::size_t s = 0uz; s < num_states; ++s) {
                state_probs[s] = static_cast<double>(state_wins[s]) / n_d;
            }
        }
        return WHEEL_OK;
    });
}

} // extern "C"
