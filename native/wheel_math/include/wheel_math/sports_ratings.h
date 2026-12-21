/**
 * @file sports_ratings.h
 * @brief Sports scoring power laws, pairwise rating systems, and multi-competitor
 *        ranking/tie models (PDF Section 2.1 Part 1 & Worked Example Section 3.1).
 *
 * @section overview Mathematical Specification (PDF Sections 2.1 & 3.1)
 * Covers binary head-to-head, three-way Win/Draw/Loss, four-way Regulation/OT,
 * and n-way outright tournament/ranking models:
 *
 * @verbatim
 *   Scoring Totals (PF, PA, G) --[ Pythagenpat / Pythagenport ]--> dynamic gamma
 *                              --[ Miller Translated Weibull ]----> P_win in (0, 1)
 *                              --[ Bill James Log5 (h) ]----------> head-to-head p_{A,B}
 *
 *   Player Ratings (r, RD, sigma) --[ Elo / Glicko-1 / Glicko-2 ]--> p_{ij} (quadrature RD)
 *
 *   Log-Strengths (beta_i, eta, nu):
 *     - n = 2 / n > 2  --[ Bradley-Terry / Plackett-Luce ]---------> Delta^(n-1) & P(rank order)
 *     - n = 3          --[ Bradley-Terry-Davidson ]----------------> (p_W, p_D, p_L) in Delta^2
 *     - n = 4          --[ Generalized Davidson OT ]---------------> (p_RW, p_OTW, p_OTL, p_RL)
 * @endverbatim
 *
 * @section guarantees Numerical Stability & Thread-Safety
 * - Pythagorean expectation and all Bradley-Terry / Plackett-Luce / Davidson
 *   probabilities are evaluated in log-space with max-shift normalization to
 *   prevent overflow for large exponents (e.g., NBA gamma ~ 16.5) or large
 *   log-strengths.
 * - Glicko-2 strictly applies symmetric quadrature predictive deviation
 *   sqrt(phi_i*^2 + phi_j*^2) (never the asymmetric update helper).
 * - All functions are pure, stateless, thread-safe, and `noexcept` at the C ABI.
 */

#pragma once

#include "wheel_math/abi.h"

#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Output bundle for the 3-way Bradley-Terry-Davidson model (PDF Sections 2.1 & 3.1).
 *
 * Includes both the mutually exclusive simplex probabilities (p_W, p_D, p_L) and
 * the unnormalized intermediate quantities (tilde_pi_A, tilde_pi_B, tie term, Z)
 * used in Section 3.1's worked walkthrough.
 */
typedef struct wheel_btd_result_t {
    /** Venue-adjusted home worth exp(beta_home + home_advantage), or +inf if overflowed. */
    double worth_home;
    /** Away worth exp(beta_away), or +inf if overflowed. */
    double worth_away;
    /** Geometric-mean tie term nu * sqrt(worth_home * worth_away). */
    double tie_term;
    /** Partition sum Z = worth_home + tie_term + worth_away. */
    double partition_sum;
    /** Coherent probability of Home Win p_W in (0, 1). */
    double prob_home_win;
    /** Coherent probability of Draw p_D in [0, 1). */
    double prob_draw;
    /** Coherent probability of Away Win p_L in (0, 1). */
    double prob_away_win;
} wheel_btd_result_t;

/**
 * @brief Output bundle for the 4-way Generalized Davidson overtime model (PDF Section 2.1).
 */
typedef struct wheel_davidson4_result_t {
    /** Coherent probability of Home Regulation Win. */
    double prob_reg_win;
    /** Coherent probability of Home Overtime Win. */
    double prob_ot_win;
    /** Coherent probability of Home Overtime Loss (Away OT Win). */
    double prob_ot_loss;
    /** Coherent probability of Home Regulation Loss (Away Reg Win). */
    double prob_reg_loss;
} wheel_davidson4_result_t;

/* -------------------------------------------------------------------------- */
/* Scoring Power Laws & Log5 (PDF Section 2.1)                                */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes Bill James's Pythagorean Expectation with Steven Miller's (2007)
 *        translated-Weibull shift beta:
 *        P_win = (PF - beta)^gamma / [(PF - beta)^gamma + (PA - beta)^gamma].
 *
 * Use `weibull_shift = 0.0` for standard continuous approximations or `-0.5` for
 * low-scoring integer sports such as NHL hockey (Dayaratna & Miller 2013).
 *
 * @param[in]  points_for     Points/runs/goals scored (must satisfy PF > weibull_shift).
 * @param[in]  points_against Points/runs/goals allowed (must satisfy PA > weibull_shift).
 * @param[in]  exponent       Sport-specific shape exponent gamma > 0.
 * @param[in]  weibull_shift  Weibull translation parameter beta (finite).
 * @param[out] out_win_prob   Caller-allocated pointer receiving P_win in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_pythagorean_expectation(
    double points_for,
    double points_against,
    double exponent,
    double weibull_shift,
    double* out_win_prob) WHEEL_NOEXCEPT;

/**
 * @brief Computes David Smyth's dynamic Pythagenpat exponent:
 *        gamma_pat = ((PF + PA) / G)^0.285.
 *
 * @param[in]  points_for     Cumulative points/runs scored (>= 0).
 * @param[in]  points_against Cumulative points/runs allowed (>= 0; PF + PA > 0).
 * @param[in]  games_played   Number of games played G > 0.
 * @param[out] out_exponent   Caller-allocated pointer receiving gamma_pat > 0.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_pythagenpat_exponent(
    double points_for,
    double points_against,
    double games_played,
    double* out_exponent) WHEEL_NOEXCEPT;

/**
 * @brief Computes Clay Davenport's dynamic Pythagenport exponent:
 *        gamma_port = 1.50 * log10((PF + PA) / G) + 0.45.
 *
 * Returns `WHEEL_ERR_DOMAIN` if combined scoring per game is so low that gamma_port <= 0.
 *
 * @param[in]  points_for     Cumulative points/runs scored (>= 0).
 * @param[in]  points_against Cumulative points/runs allowed (>= 0; PF + PA > 0).
 * @param[in]  games_played   Number of games played G > 0.
 * @param[out] out_exponent   Caller-allocated pointer receiving gamma_port > 0.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_pythagenport_exponent(
    double points_for,
    double points_against,
    double games_played,
    double* out_exponent) WHEEL_NOEXCEPT;

/**
 * @brief Computes Bill James's Log5 single-game head-to-head win probability with
 *        league home-team win rate h in (0, 1) (use h = 0.5 for neutral venue):
 *        p_{A,B} = [p_A(1 - p_B)h] / [p_A(1 - p_B)h + (1 - p_A)p_B(1 - h)].
 *
 * @param[in]  prob_a          Team A's expected win probability vs. a .500 opponent, in (0, 1).
 * @param[in]  prob_b          Team B's expected win probability vs. a .500 opponent, in (0, 1).
 * @param[in]  home_win_rate   League-wide home win rate h in (0, 1) (0.5 = neutral venue).
 * @param[out] out_prob_a_wins Caller-allocated pointer receiving P(A beats B) in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_log5(
    double prob_a,
    double prob_b,
    double home_win_rate,
    double* out_prob_a_wins) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Pairwise & Multi-Competitor Rating Models (PDF Sections 2.1 & 3.1)         */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes pairwise binary Elo win probability:
 *        p_{A,B} = 1 / (1 + 10^(-(rating_a - rating_b) / scale)).
 *
 * @param[in]  rating_a        Player/Team A rating (finite).
 * @param[in]  rating_b        Player/Team B rating (finite).
 * @param[in]  scale           Logistic rating scale (> 0, classically 400.0).
 * @param[out] out_prob_a_wins Caller-allocated pointer receiving P(A beats B) in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_elo_win_probability(
    double rating_a,
    double rating_b,
    double scale,
    double* out_prob_a_wins) WHEEL_NOEXCEPT;

/**
 * @brief Computes Mark Glickman's (1999) Glicko-1 pairwise predictive win probability
 *        attenuated by the combined quadrature rating deviation sqrt(RD_a^2 + RD_b^2).
 *
 * @param[in]  rating_a        Player A Glicko rating (finite).
 * @param[in]  rd_a            Player A rating deviation (>= 0).
 * @param[in]  rating_b        Player B Glicko rating (finite).
 * @param[in]  rd_b            Player B rating deviation (>= 0).
 * @param[out] out_prob_a_wins Caller-allocated pointer receiving P(A beats B) in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_glicko1_win_probability(
    double rating_a,
    double rd_a,
    double rating_b,
    double rd_b,
    double* out_prob_a_wins) WHEEL_NOEXCEPT;

/**
 * @brief Computes Mark Glickman's Glicko-2 pairwise predictive win probability on the
 *        internal scale (mu = (r - 1500)/173.7178, phi = RD/173.7178) with pre-match
 *        volatility inflation phi* = sqrt(phi^2 + sigma^2) and symmetric quadrature
 *        uncertainty sqrt(phi_a*^2 + phi_b*^2).
 *
 * Pass `volatility_a = 0.0` / `volatility_b = 0.0` if `rd_a` / `rd_b` already reflect
 * pre-match volatility inflation.
 *
 * @param[in]  rating_a        Player A Glicko-2 rating on classical scale (finite).
 * @param[in]  rd_a            Player A rating deviation on classical scale (>= 0).
 * @param[in]  volatility_a    Player A Glicko-2 skill volatility sigma_a (>= 0).
 * @param[in]  rating_b        Player B Glicko-2 rating on classical scale (finite).
 * @param[in]  rd_b            Player B rating deviation on classical scale (>= 0).
 * @param[in]  volatility_b    Player B Glicko-2 skill volatility sigma_b (>= 0).
 * @param[out] out_prob_a_wins Caller-allocated pointer receiving P(A beats B) in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_glicko2_win_probability(
    double rating_a,
    double rd_a,
    double volatility_a,
    double rating_b,
    double rd_b,
    double volatility_b,
    double* out_prob_a_wins) WHEEL_NOEXCEPT;

/**
 * @brief Computes Bradley-Terry (n = 2) and Plackett-Luce (n > 2) outright win
 *        probabilities p_i = exp(beta_i) / sum_k exp(beta_k) across an active field.
 *
 * @param[in]  log_abilities Array of `count` finite competitor log-abilities beta_i.
 * @param[in]  count         Number of competitors (must be >= 2).
 * @param[out] out_probs     Caller-allocated array of length `count` receiving simplex probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_INVALID_ARGUMENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_plackett_luce_win_probs(
    const double* log_abilities,
    size_t count,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Computes the exact Plackett-Luce probability of observing a complete rank
 *        ordering `rank_order[0] > rank_order[1] > ... > rank_order[count - 1]`.
 *
 * @param[in]  log_abilities Array of `count` finite competitor log-abilities beta_i.
 * @param[in]  count         Number of competitors (must be >= 2).
 * @param[in]  rank_order    Permutation of indices {0, ..., count - 1} from 1st to last place.
 * @param[out] out_prob      Caller-allocated pointer receiving exact ranking probability in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_plackett_luce_ranking_prob(
    const double* log_abilities,
    size_t count,
    const size_t* rank_order,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Computes Roger Davidson's (1970) 3-way Bradley-Terry-Davidson Win/Draw/Loss
 *        simplex and intermediate worth/partition values (PDF Sections 2.1 & 3.1).
 *
 * @param[in]  log_strength_home Home team log-strength beta_A (finite).
 * @param[in]  log_strength_away Away team log-strength beta_B (finite).
 * @param[in]  home_advantage    Additive log-odds home-venue advantage eta (finite; 0 = neutral).
 * @param[in]  tie_parameter     Non-negative tie prevalence parameter nu >= 0 (0 = Bradley-Terry).
 * @param[out] out_result        Caller-allocated struct receiving simplex probabilities and intermediates.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_bradley_terry_davidson(
    double log_strength_home,
    double log_strength_away,
    double home_advantage,
    double tie_parameter,
    wheel_btd_result_t* out_result) WHEEL_NOEXCEPT;

/**
 * @brief Computes the 4-way Generalized Davidson overtime simplex (Regulation Win,
 *        Overtime Win, Overtime Loss, Regulation Loss) from PDF Section 2.1.
 *
 * @param[in]  log_strength_home Home team log-strength beta_A (finite).
 * @param[in]  log_strength_away Away team log-strength beta_B (finite).
 * @param[in]  home_advantage    Additive log-odds home-venue advantage eta (finite; 0 = neutral).
 * @param[in]  tie_parameter     Non-negative overtime/tie scale parameter nu >= 0.
 * @param[out] out_result        Caller-allocated struct receiving the 4-way simplex probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_davidson_four_way(
    double log_strength_home,
    double log_strength_away,
    double home_advantage,
    double tie_parameter,
    wheel_davidson4_result_t* out_result) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
