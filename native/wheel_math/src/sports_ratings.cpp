/**
 * @file sports_ratings.cpp
 * @brief Implementation of PDF Section 2.1 Part 1 & Section 3.1 sports power laws,
 *        rating models (Elo, Glicko-1, Glicko-2), Plackett-Luce, and Davidson 3/4-way models.
 */

// SF.5: Include our own public header first to verify standalone compilability.
#include "wheel_math/sports_ratings.h"
#include "wheel_math/coherence.h"
#include "wheel_math/validation.hpp"

#include <boost/math/constants/constants.hpp>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace wheel::math::detail {

static_assert(std::is_standard_layout_v<wheel_btd_result_t>,
              "wheel_btd_result_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_btd_result_t>,
              "wheel_btd_result_t must be trivially copyable for C ABI interop");
static_assert(std::is_standard_layout_v<wheel_davidson4_result_t>,
              "wheel_davidson4_result_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_davidson4_result_t>,
              "wheel_davidson4_result_t must be trivially copyable for C ABI interop");

namespace {

inline constexpr double kGlicko2Scale = 173.7178;
inline constexpr double kGlicko2BaseRating = 1500.0;
inline constexpr double kPythagenpatPower = 0.285;
inline constexpr double kPythagenportSlope = 1.50;
inline constexpr double kPythagenportIntercept = 0.45;

/**
 * @brief Evaluates the logistic sigmoid 1 / (1 + exp(-x)) without overflow for any finite x.
 */
[[nodiscard]] double stable_sigmoid(double x) noexcept {
    if (x >= 0.0) {
        const double z = std::exp(-x);
        return 1.0 / (1.0 + z);
    }
    const double z = std::exp(x);
    return z / (1.0 + z);
}

/**
 * @brief Computes max-shifted log-sum-exp over a small fixed-size array of log weights.
 */
template <std::size_t N>
[[nodiscard]] double small_lse(const std::array<double, N>& log_weights) noexcept {
    double max_val = log_weights[0UZ];
    for (std::size_t i = 1UZ; i < N; ++i) {
        if (log_weights[i] > max_val) {
            max_val = log_weights[i];
        }
    }
    double sum = 0.0;
    for (const double w : log_weights) {
        sum += std::exp(w - max_val);
    }
    return max_val + std::log(sum);
}

} // namespace

} // namespace wheel::math::detail

#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wunsafe-buffer-usage"
#endif

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_pythagorean_expectation(
    double points_for,
    double points_against,
    double exponent,
    double weibull_shift,
    double* out_win_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_win_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(points_for) || !is_finite(points_against) || !is_finite(weibull_shift)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(exponent)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double shifted_pf = points_for - weibull_shift;
        const double shifted_pa = points_against - weibull_shift;
        if (!is_positive_finite(shifted_pf) || !is_positive_finite(shifted_pa)) {
            return WHEEL_ERR_DOMAIN;
        }

        // Evaluate in log-space: 1 / (1 + exp(gamma * (ln(PA - beta) - ln(PF - beta))))
        // to avoid pow() overflow for high-exponent sports (e.g., NBA gamma ~ 16.5).
        const double log_odds = exponent * (std::log(shifted_pf) - std::log(shifted_pa));
        *out_win_prob = stable_sigmoid(log_odds);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_pythagenpat_exponent(
    double points_for,
    double points_against,
    double games_played,
    double* out_exponent) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_exponent == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_non_negative_finite(points_for) || !is_non_negative_finite(points_against)) {
            return WHEEL_ERR_DOMAIN;
        }
        if (!is_positive_finite(games_played)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double total_scoring = points_for + points_against;
        if (!is_positive_finite(total_scoring)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double rpg = total_scoring / games_played;
        const double gamma = std::pow(rpg, kPythagenpatPower);
        if (!is_positive_finite(gamma)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }

        *out_exponent = gamma;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_pythagenport_exponent(
    double points_for,
    double points_against,
    double games_played,
    double* out_exponent) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_exponent == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_non_negative_finite(points_for) || !is_non_negative_finite(points_against)) {
            return WHEEL_ERR_DOMAIN;
        }
        if (!is_positive_finite(games_played)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double total_scoring = points_for + points_against;
        if (!is_positive_finite(total_scoring)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double rpg = total_scoring / games_played;
        const double gamma = kPythagenportSlope * std::log10(rpg) + kPythagenportIntercept;
        // PDF Section 2.1 notes Pythagenport eventually turns negative at ultra-low RPG.
        if (!is_positive_finite(gamma)) {
            return WHEEL_ERR_DOMAIN;
        }

        *out_exponent = gamma;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_log5(
    double prob_a,
    double prob_b,
    double home_win_rate,
    double* out_prob_a_wins) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob_a_wins == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_probability_open(prob_a) || !is_probability_open(prob_b) || !is_probability_open(home_win_rate)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double num = prob_a * (1.0 - prob_b) * home_win_rate;
        const double alt = (1.0 - prob_a) * prob_b * (1.0 - home_win_rate);
        const double denom = num + alt;
        if (!is_positive_finite(denom)) {
            return WHEEL_ERR_NUMERICAL_OVERFLOW;
        }

        *out_prob_a_wins = num / denom;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_elo_win_probability(
    double rating_a,
    double rating_b,
    double scale,
    double* out_prob_a_wins) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob_a_wins == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(rating_a) || !is_finite(rating_b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_positive_finite(scale)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double ln10 = boost::math::constants::ln_ten<double>();
        const double logit = ln10 * (rating_a - rating_b) / scale;
        *out_prob_a_wins = stable_sigmoid(logit);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_glicko1_win_probability(
    double rating_a,
    double rd_a,
    double rating_b,
    double rd_b,
    double* out_prob_a_wins) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob_a_wins == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(rating_a) || !is_finite(rating_b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(rd_a) || !is_non_negative_finite(rd_b)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double ln10 = boost::math::constants::ln_ten<double>();
        const double pi = boost::math::constants::pi<double>();
        const double q = ln10 / 400.0;
        const double combined_rd = std::hypot(rd_a, rd_b);
        const double g_val = 1.0 / std::sqrt(1.0 + (3.0 * q * q * combined_rd * combined_rd) / (pi * pi));
        const double logit = ln10 * g_val * (rating_a - rating_b) / 400.0;

        *out_prob_a_wins = stable_sigmoid(logit);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_glicko2_win_probability(
    double rating_a,
    double rd_a,
    double volatility_a,
    double rating_b,
    double rd_b,
    double volatility_b,
    double* out_prob_a_wins) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_prob_a_wins == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(rating_a) || !is_finite(rating_b)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(rd_a) || !is_non_negative_finite(rd_b) ||
            !is_non_negative_finite(volatility_a) || !is_non_negative_finite(volatility_b)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double mu_a = (rating_a - kGlicko2BaseRating) / kGlicko2Scale;
        const double mu_b = (rating_b - kGlicko2BaseRating) / kGlicko2Scale;
        const double phi_a_star = std::hypot(rd_a / kGlicko2Scale, volatility_a);
        const double phi_b_star = std::hypot(rd_b / kGlicko2Scale, volatility_b);
        const double combined_phi = std::hypot(phi_a_star, phi_b_star);

        const double pi = boost::math::constants::pi<double>();
        const double g_val = 1.0 / std::sqrt(1.0 + (3.0 * combined_phi * combined_phi) / (pi * pi));
        const double logit = g_val * (mu_a - mu_b);

        *out_prob_a_wins = stable_sigmoid(logit);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_plackett_luce_win_probs(
    const double* log_abilities,
    size_t count,
    double* out_probs) {
    // Outright field win probability under Plackett-Luce / Bradley-Terry is exact
    // temperature-1 shifted Softmax over competitor log-abilities (PDF Section 2.1).
    return wheel_math_softmax(log_abilities, count, 1.0, out_probs, nullptr);
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_plackett_luce_ranking_prob(
    const double* log_abilities,
    size_t count,
    const size_t* rank_order,
    double* out_prob) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (log_abilities == nullptr || rank_order == nullptr || out_prob == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (count < 2UZ) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }

        const std::span<const double> beta(log_abilities, count);
        const std::span<const std::size_t> order(rank_order, count);

        for (const double b : beta) {
            if (!is_finite(b)) {
                return WHEEL_ERR_INVALID_ARGUMENT;
            }
        }

        // Verify rank_order is a valid bijection (permutation) of {0, ..., count - 1}.
        std::vector<std::uint8_t> seen(count, 0U);
        for (const std::size_t idx : order) {
            if (idx >= count || seen[idx] != 0U) {
                return WHEEL_ERR_DOMAIN;
            }
            seen[idx] = 1U;
        }

        // Accumulate log P(i_1 > ... > i_n) = sum_{m=0}^{n-2} [beta_{i_m} - LSE(beta_{i_m .. i_{n-1}})].
        double log_prob = 0.0;
        for (std::size_t m = 0UZ; m + 1UZ < count; ++m) {
            double max_beta = beta[order[m]];
            for (std::size_t r = m + 1UZ; r < count; ++r) {
                if (beta[order[r]] > max_beta) {
                    max_beta = beta[order[r]];
                }
            }
            double sum_exp = 0.0;
            for (std::size_t r = m; r < count; ++r) {
                sum_exp += std::exp(beta[order[r]] - max_beta);
            }
            const double lse = max_beta + std::log(sum_exp);
            log_prob += (beta[order[m]] - lse);
        }

        *out_prob = std::exp(log_prob);
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_bradley_terry_davidson(
    double log_strength_home,
    double log_strength_away,
    double home_advantage,
    double tie_parameter,
    wheel_btd_result_t* out_result) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(log_strength_home) || !is_finite(log_strength_away) || !is_finite(home_advantage)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(tie_parameter)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double log_a = log_strength_home + home_advantage;
        const double log_b = log_strength_away;

        double prob_w = 0.0;
        double prob_d = 0.0;
        double prob_l = 0.0;

        if (tie_parameter == 0.0) {
            // Reduces exactly to binary Bradley-Terry when nu == 0.
            prob_w = stable_sigmoid(log_a - log_b);
            prob_d = 0.0;
            prob_l = 1.0 - prob_w;
        } else {
            const double log_tie = std::log(tie_parameter) + 0.5 * (log_a + log_b);
            const std::array<double, 3> logs{log_a, log_tie, log_b};
            const double lse = small_lse(logs);
            prob_w = std::exp(log_a - lse);
            prob_d = std::exp(log_tie - lse);
            prob_l = std::exp(log_b - lse);
        }

        const double worth_home = std::exp(log_a);
        const double worth_away = std::exp(log_b);
        const double tie_term = (tie_parameter == 0.0) ? 0.0 : (tie_parameter * std::exp(0.5 * (log_a + log_b)));
        const double partition_sum = worth_home + tie_term + worth_away;

        out_result->worth_home = worth_home;
        out_result->worth_away = worth_away;
        out_result->tie_term = tie_term;
        out_result->partition_sum = partition_sum;
        out_result->prob_home_win = prob_w;
        out_result->prob_draw = prob_d;
        out_result->prob_away_win = prob_l;
        return WHEEL_OK;
    });
}

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_davidson_four_way(
    double log_strength_home,
    double log_strength_away,
    double home_advantage,
    double tie_parameter,
    wheel_davidson4_result_t* out_result) {
    return wheel::math::detail::ffi_guard([=]() -> wheel_status_t {
        using namespace wheel::math::detail;

        if (out_result == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }
        if (!is_finite(log_strength_home) || !is_finite(log_strength_away) || !is_finite(home_advantage)) {
            return WHEEL_ERR_INVALID_ARGUMENT;
        }
        if (!is_non_negative_finite(tie_parameter)) {
            return WHEEL_ERR_DOMAIN;
        }

        const double log_a = log_strength_home + home_advantage;
        const double log_b = log_strength_away;

        if (tie_parameter == 0.0) {
            const double pw = stable_sigmoid(log_a - log_b);
            out_result->prob_reg_win = pw;
            out_result->prob_ot_win = 0.0;
            out_result->prob_ot_loss = 0.0;
            out_result->prob_reg_loss = 1.0 - pw;
            return WHEEL_OK;
        }

        // PDF Section 2.1 p. 10:
        // Regulation Win: tilde_pi_i
        // OT Win:         nu * tilde_pi_i^(2/3) * tilde_pi_j^(1/3)
        // OT Loss:        nu * tilde_pi_i^(1/3) * tilde_pi_j^(2/3)
        // Regulation Loss: tilde_pi_j
        const double ln_nu = std::log(tie_parameter);
        const double log_ot_win = ln_nu + (2.0 / 3.0) * log_a + (1.0 / 3.0) * log_b;
        const double log_ot_loss = ln_nu + (1.0 / 3.0) * log_a + (2.0 / 3.0) * log_b;

        const std::array<double, 4> logs{log_a, log_ot_win, log_ot_loss, log_b};
        const double lse = small_lse(logs);

        out_result->prob_reg_win = std::exp(log_a - lse);
        out_result->prob_ot_win = std::exp(log_ot_win - lse);
        out_result->prob_ot_loss = std::exp(log_ot_loss - lse);
        out_result->prob_reg_loss = std::exp(log_b - lse);
        return WHEEL_OK;
    });
}

} // extern "C"

#if defined(__clang__)
#pragma clang diagnostic pop
#endif
