/**
 * @file sports_scores.h
 * @brief Discrete score-distribution and margin-of-victory models for unit-step sports
 *        (PDF Section 2.1 Part 2, pp. 11-14).
 *
 * @section overview Mathematical Specification (PDF Section 2.1 Part 2)
 * Implements four families of discrete scoring models mapping team scoring rates
 * and dispersion/correlation parameters onto exact scoreline PMFs and 3-way
 * Win/Draw/Loss probability simplexes Delta^2:
 *
 * @verbatim
 *   (lambda, mu, rho)       --[ Dixon-Coles (1997) ]-------> P(X=x, Y=y) & (p_W, p_D, p_L)
 *   (lambda1, lambda2, l3)  --[ Bivariate Poisson / DIBP ]-> P(X=x, Y=y)
 *   (lambda1, lambda2)      --[ Skellam (Bessel I_|k|) ]---> P(Z=k) & (p_W, p_D, p_L)
 *   (mu_X, r_X, mu_Y, r_Y)  --[ Negative Binomial Conv. ]--> P(Z=k) & (p_W, p_D, p_L)
 * @endverbatim
 *
 * @section guarantees Numerical Stability, Complexity & Thread-Safety
 * - Dixon-Coles strictly validates `max(-1/lambda, -1/mu) <= rho <= min(1, 1/(lambda*mu))`
 *   and evaluates 3-way match probabilities analytically via exact Skellam + 4-cell
 *   delta (zero grid truncation error).
 * - Bivariate Poisson and Negative Binomial PMFs evaluate in log-space (`lgamma`)
 *   to prevent factorial overflow on large score counts.
 * - Negative Binomial 3-way match probabilities use O(K) prefix-sum convolution
 *   over adaptive support covering 1 - 1e-13 cumulative probability mass.
 * - All functions are pure, stateless, thread-safe, and `noexcept` at the C ABI.
 */

#pragma once

#include "wheel_math/abi.h"

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Coherent three-way match outcome simplex (Home Win / Draw / Away Win) in Delta^2.
 */
typedef struct wheel_three_way_result_t {
    /** Probability that Home score strictly exceeds Away score: P(X > Y). */
    double prob_home_win;
    /** Probability of a tie: P(X == Y). */
    double prob_draw;
    /** Probability that Away score strictly exceeds Home score: P(X < Y). */
    double prob_away_win;
} wheel_three_way_result_t;

/* -------------------------------------------------------------------------- */
/* Dixon-Coles Low-Scoring Poisson (PDF Section 2.1, pp. 11, 13-14)           */
/* -------------------------------------------------------------------------- */

/**
 * @brief Evaluates the Dixon-Coles (1997) joint scoreline probability P(X = home_goals, Y = away_goals).
 *
 * Enforces exact feasibility bounds `max(-1/lambda_home, -1/mu_away) <= rho <= min(1, 1/(lambda_home * mu_away))`
 * so all adjusted cells remain non-negative and marginal Poisson laws are preserved.
 *
 * @param[in]  lambda_home Expected home scoring rate lambda > 0.
 * @param[in]  mu_away     Expected away scoring rate mu > 0.
 * @param[in]  rho         Low-score dependence parameter within feasibility bounds.
 * @param[in]  home_goals  Non-negative integer home score x.
 * @param[in]  away_goals  Non-negative integer away score y.
 * @param[out] out_prob    Caller-allocated pointer receiving P(X = x, Y = y).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dixon_coles_pmf(
    double lambda_home,
    double mu_away,
    double rho,
    uint32_t home_goals,
    uint32_t away_goals,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates exact 3-way (Home Win / Draw / Away Win) probabilities under Dixon-Coles (1997).
 *
 * Combines exact Skellam(lambda_home, mu_away) match probabilities with the exact analytical
 * 4-cell adjustment on {(0,0), (0,1), (1,0), (1,1)} for zero truncation error.
 *
 * @param[in]  lambda_home Expected home scoring rate lambda > 0.
 * @param[in]  mu_away     Expected away scoring rate mu > 0.
 * @param[in]  rho         Low-score dependence parameter within feasibility bounds.
 * @param[out] out_result  Caller-allocated struct receiving (p_W, p_D, p_L) in Delta^2.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dixon_coles_match_probs(
    double lambda_home,
    double mu_away,
    double rho,
    wheel_three_way_result_t* out_result) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Bivariate Poisson, DIBP & Skellam Margin (PDF Section 2.1, pp. 11-14)      */
/* -------------------------------------------------------------------------- */

/**
 * @brief Evaluates Karlis & Ntzoufras's (2003) Bivariate Poisson BP(lambda1, lambda2, lambda3)
 *        joint scoreline PMF P(X = home_goals, Y = away_goals), where Cov(X, Y) = lambda3 >= 0.
 *
 * Reduces identically to independent Double-Poisson when `lambda3 == 0.0`.
 *
 * @param[in]  lambda1    Net home-specific scoring rate (> 0).
 * @param[in]  lambda2    Net away-specific scoring rate (> 0).
 * @param[in]  lambda3    Shared scoring covariance component (>= 0).
 * @param[in]  home_goals Non-negative integer home score x.
 * @param[in]  away_goals Non-negative integer away score y.
 * @param[out] out_prob   Caller-allocated pointer receiving P(X = x, Y = y).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_bivariate_poisson_pmf(
    double lambda1,
    double lambda2,
    double lambda3,
    uint32_t home_goals,
    uint32_t away_goals,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates Karlis & Ntzoufras's Diagonal-Inflated Bivariate Poisson (DIBP) joint PMF:
 *        P_DIBP(x, y) = (1 - p) * P_BP(x, y) + 1{x == y} * p * Poisson(x; diag_theta).
 *
 * @param[in]  lambda1          Net home-specific scoring rate (> 0).
 * @param[in]  lambda2          Net away-specific scoring rate (> 0).
 * @param[in]  lambda3          Shared scoring covariance component (>= 0).
 * @param[in]  inflation_weight Diagonal mixture weight p in [0, 1].
 * @param[in]  diag_theta       Poisson rate >= 0 for the inflated diagonal draws (0 => 0-0 mass).
 * @param[in]  home_goals       Non-negative integer home score x.
 * @param[in]  away_goals       Non-negative integer away score y.
 * @param[out] out_prob         Caller-allocated pointer receiving P_DIBP(x, y).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dibp_pmf(
    double lambda1,
    double lambda2,
    double lambda3,
    double inflation_weight,
    double diag_theta,
    uint32_t home_goals,
    uint32_t away_goals,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates the Skellam(lambda1, lambda2) margin-of-victory PMF P(Z = margin_k)
 *        where Z = X - Y and any shared Bivariate Poisson component lambda3 cancels identically.
 *
 * @param[in]  lambda1  Net home-specific scoring rate (> 0).
 * @param[in]  lambda2  Net away-specific scoring rate (> 0).
 * @param[in]  margin_k Integer goal/run differential k = X - Y.
 * @param[out] out_prob Caller-allocated pointer receiving P(Z = k) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NUMERICAL_OVERFLOW`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skellam_pmf(
    double lambda1,
    double lambda2,
    int32_t margin_k,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates exact 3-way (Home Win / Draw / Away Win) probabilities from the Skellam(lambda1, lambda2)
 *        margin-of-victory distribution (PDF Section 2.1, pp. 12-13).
 *
 * @param[in]  lambda1    Net home-specific scoring rate (> 0).
 * @param[in]  lambda2    Net away-specific scoring rate (> 0).
 * @param[out] out_result Caller-allocated struct receiving (p_W, p_D, p_L) in Delta^2.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NON_CONVERGENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skellam_match_probs(
    double lambda1,
    double lambda2,
    wheel_three_way_result_t* out_result) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Negative Binomial Overdispersed Score Models (PDF Section 2.1, pp. 12, 14) */
/* -------------------------------------------------------------------------- */

/**
 * @brief Evaluates the Negative Binomial score PMF P_NB(X = count_x | mean, dispersion_r)
 *        with Var(X) = mean + mean^2 / dispersion_r (converges to Poisson as r -> +inf).
 *
 * @param[in]  mean         Expected score mu > 0.
 * @param[in]  dispersion_r Inverse-dispersion shape parameter r > 0.
 * @param[in]  count_x      Non-negative integer score x.
 * @param[out] out_prob     Caller-allocated pointer receiving P_NB(X = x).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_pmf(
    double mean,
    double dispersion_r,
    uint32_t count_x,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates the discrete-convolution margin-of-victory PMF P(X - Y = margin_k)
 *        for independent Negative Binomial scores X ~ NB(mean_home, r_home) and Y ~ NB(mean_away, r_away).
 *
 * @param[in]  mean_home Expected home score (> 0).
 * @param[in]  r_home    Home inverse-dispersion parameter (> 0).
 * @param[in]  mean_away Expected away score (> 0).
 * @param[in]  r_away    Away inverse-dispersion parameter (> 0).
 * @param[in]  margin_k  Integer goal/run differential k = X - Y.
 * @param[out] out_prob  Caller-allocated pointer receiving P(X - Y = k).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NON_CONVERGENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_margin_pmf(
    double mean_home,
    double r_home,
    double mean_away,
    double r_away,
    int32_t margin_k,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates 3-way (Home Win / Draw / Away Win) match probabilities via O(K) prefix-sum
 *        discrete convolution of independent Negative Binomial score distributions.
 *
 * @param[in]  mean_home  Expected home score (> 0).
 * @param[in]  r_home     Home inverse-dispersion parameter (> 0).
 * @param[in]  mean_away  Expected away score (> 0).
 * @param[in]  r_away     Away inverse-dispersion parameter (> 0).
 * @param[out] out_result Caller-allocated struct receiving (p_W, p_D, p_L) in Delta^2.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NON_CONVERGENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_match_probs(
    double mean_home,
    double r_home,
    double mean_away,
    double r_away,
    wheel_three_way_result_t* out_result) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
