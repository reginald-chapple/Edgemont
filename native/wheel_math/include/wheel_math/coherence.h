/**
 * @file coherence.h
 * @brief Cross-domain simplex coherence, fair zero-margin odds bijections, and
 *        strictly proper multi-class calibration scoring rules (PDF Section 2.6).
 *
 * @section overview Mathematical Specification (PDF Section 2.6)
 * Implements the three foundational simplex operators, exact zero-margin odds
 * bijections on (0, 1), and strictly proper verification metrics:
 *
 * @verbatim
 *   Domain Worths v_i > 0     --[ Luce Ratio ]---------> p in Delta^(n-1)
 *   Domain Logits u_i in R    --[ LSE Softmax (gamma) ]-> p in int(Delta^(n-1))
 *   Compositional y in R^(n-1)--[ alr^-1 / ilr^-1 ]-----> p in int(Delta^(n-1))
 *                                                           |
 *                     +-------------------------------------+--------------------+
 *                     v                                                          v
 *          [Fair Odds Bijections]                                  [Proper Scoring Rules]
 *          d_i = 1/p_i, f_i = d_i - 1                              BS_multi in [0, 2]
 *          A_i = -100 p_i/(1-p_i) (p_i > 0.5)                      BS_binary in [0, 1]
 *              | +100 (1-p_i)/p_i (p_i <= 0.5)                     Log-Loss (nats)
 *                                                                  Gaussian & Grid CRPS
 * @endverbatim
 *
 * @section guarantees Numerical Stability & Thread-Safety
 * - Log-Sum-Exp and Softmax use Blanchard-Higham-Higham shifted `log1p` with
 *   Neumaier compensated summation to prevent overflow above ~709.78, underflow
 *   below ~-745.13, and tiny-gap cancellation.
 * - `ilr` uses the orthonormal Helmert basis in log-space, avoiding raw product
 *   overflow for high-dimensional simplexes.
 * - All functions are pure, stateless, thread-safe, `noexcept` at the C ABI
 *   boundary, and write strictly into caller-allocated buffers.
 */

#pragma once

#include "wheel_math/abi.h"

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Coherent zero-margin odds bundle for a single mutually exclusive outcome.
 *
 * Standard-layout, trivially copyable POD struct for direct blittable C# marshaling.
 */
typedef struct wheel_fair_odds_t {
    /** True event probability p_i in (0, 1). */
    double probability;
    /** Fair Decimal odds d_i = 1 / p_i in (1, +inf). */
    double decimal_odds;
    /** Fair Fractional odds f_i = (1 - p_i) / p_i = d_i - 1 in (0, +inf). */
    double fractional_odds;
    /** Fair American (Moneyline) odds A_i in (-inf, -100] U [+100, +inf); p = 0.5 maps to +100. */
    double american_odds;
} wheel_fair_odds_t;

/* -------------------------------------------------------------------------- */
/* Simplex Normalization Operators (PDF Section 2.6)                          */
/* -------------------------------------------------------------------------- */

/**
 * @brief Normalizes strictly positive ratio-scale worths onto the probability simplex
 *        using Luce's (1959) Choice Axiom: p_i = v_i / sum_j v_j.
 *
 * @param[in]  worths    Array of `count` strictly positive finite worths (v_i > 0).
 * @param[in]  count     Number of outcomes (must be >= 2).
 * @param[out] out_probs Caller-allocated array of length `count` receiving coherent probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_luce_normalize(
    const double* worths,
    size_t count,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Conditions a probability vector onto a non-empty subset B of outcomes via
 *        Luce's Choice Axiom: P(i | B) = P(i | A) / sum_{j in B} P(j | A).
 *
 * Excluded outcomes (`include_mask[i] == 0`) are assigned 0.0.
 *
 * @param[in]  probs        Input non-negative finite probabilities of length `count`.
 * @param[in]  count        Total number of outcomes (must be >= 2).
 * @param[in]  include_mask Byte mask of length `count` (0 = excluded, non-zero = included).
 * @param[out] out_probs    Caller-allocated array of length `count` receiving conditioned probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_luce_condition_subset(
    const double* probs,
    size_t count,
    const uint8_t* include_mask,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Maps unconstrained real utilities onto int(Delta^(n-1)) using numerically stable
 *        temperature-scaled Log-Sum-Exp Softmax: p_i = exp(gamma * u_i - LSE(gamma * u)).
 *
 * @param[in]  logits              Array of `count` finite real utilities u_i.
 * @param[in]  count               Number of outcomes (must be >= 2).
 * @param[in]  inverse_temperature Strictly positive finite concentration parameter gamma > 0.
 * @param[out] out_probs           Caller-allocated array of length `count` receiving probabilities.
 * @param[out] out_lse             Optional pointer (may be NULL) receiving LSE(gamma * u).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`,
 *         `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NUMERICAL_OVERFLOW`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_softmax(
    const double* logits,
    size_t count,
    double inverse_temperature,
    double* out_probs,
    double* out_lse) WHEEL_NOEXCEPT;

/**
 * @brief Computes Aitchison's (1982) Additive Log-Ratio (alr) transform relative to the
 *        last outcome n: y_i = ln((p_i + eps) / (p_n + eps)) for i = 0 .. count - 2.
 *
 * @param[in]  probs             Input probabilities of length `count` (`count >= 2`).
 * @param[in]  count             Number of simplex components (must be >= 2).
 * @param[in]  smoothing_epsilon Non-negative pseudocount eps >= 0 (if 0, all p_i must be > 0).
 * @param[out] out_alr           Caller-allocated array of length `count - 1` receiving alr coordinates.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_alr_forward(
    const double* probs,
    size_t count,
    double smoothing_epsilon,
    double* out_alr) WHEEL_NOEXCEPT;

/**
 * @brief Computes the inverse Aitchison alr bijection mapping y in R^(n-1) onto int(Delta^(n-1)).
 *
 * @param[in]  alr       Array of `alr_count` finite real log-ratios (`alr_count >= 1`).
 * @param[in]  alr_count Length of `alr` (equals n - 1, must be >= 1).
 * @param[out] out_probs Caller-allocated array of length `alr_count + 1` receiving simplex probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_INVALID_ARGUMENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_alr_inverse(
    const double* alr,
    size_t alr_count,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Computes Aitchison's orthonormal Isometric Log-Ratio (ilr) transform using
 *        the standard Helmert sub-matrix basis.
 *
 * @param[in]  probs             Input probabilities of length `count` (`count >= 2`).
 * @param[in]  count             Number of simplex components (must be >= 2).
 * @param[in]  smoothing_epsilon Non-negative pseudocount eps >= 0 (if 0, all p_i must be > 0).
 * @param[out] out_ilr           Caller-allocated array of length `count - 1` receiving ilr coordinates.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ilr_forward(
    const double* probs,
    size_t count,
    double smoothing_epsilon,
    double* out_ilr) WHEEL_NOEXCEPT;

/**
 * @brief Computes the inverse orthonormal Helmert ilr transform mapping z in R^(n-1)
 *        back onto int(Delta^(n-1)).
 *
 * @param[in]  ilr       Array of `ilr_count` finite real coordinates (`ilr_count >= 1`).
 * @param[in]  ilr_count Length of `ilr` (equals n - 1, must be >= 1).
 * @param[out] out_probs Caller-allocated array of length `ilr_count + 1` receiving simplex probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_INVALID_ARGUMENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ilr_inverse(
    const double* ilr,
    size_t ilr_count,
    double* out_probs) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Fair Zero-Margin Odds Bijections (PDF Section 2.6)                         */
/* -------------------------------------------------------------------------- */

/**
 * @brief Maps a true probability p in (0, 1) to exact zero-margin Decimal, Fractional,
 *        and American (Moneyline) odds.
 *
 * @param[in]  probability Event probability strictly in (0, 1).
 * @param[out] out_odds    Caller-allocated output struct receiving all odds representations.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_probability_to_odds(
    double probability,
    wheel_fair_odds_t* out_odds) WHEEL_NOEXCEPT;

/**
 * @brief Converts fair Decimal odds d > 1 to implied probability p = 1 / d.
 *
 * @param[in]  decimal_odds Fair decimal odds strictly > 1.0.
 * @param[out] out_prob     Caller-allocated pointer receiving p in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_decimal_odds_to_probability(
    double decimal_odds,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Converts fair Fractional odds f > 0 to implied probability p = 1 / (1 + f).
 *
 * @param[in]  fractional_odds Fair fractional odds strictly > 0.0 (e.g. 2.75 for 11/4).
 * @param[out] out_prob        Caller-allocated pointer receiving p in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_fractional_odds_to_probability(
    double fractional_odds,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Converts fair American (Moneyline) odds A in (-inf, -100] U [+100, +inf)
 *        to implied probability p in (0, 1).
 *
 * Values strictly inside (-100, +100) are rejected with `WHEEL_ERR_DOMAIN`.
 *
 * @param[in]  american_odds Fair American moneyline odds.
 * @param[out] out_prob      Caller-allocated pointer receiving p in (0, 1).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_american_odds_to_probability(
    double american_odds,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Validates an open-simplex probability vector (sum p_i == 1 within `tolerance`)
 *        and converts every outcome to fair zero-margin odds.
 *
 * @param[in]  probs           Array of `count` probabilities each strictly in (0, 1).
 * @param[in]  count           Number of mutually exclusive outcomes (must be >= 2).
 * @param[in]  tolerance       Maximum allowed |sum(p_i) - 1.0| deviation (must be >= 0).
 * @param[out] out_odds        Caller-allocated array of length `count` receiving fair odds.
 * @param[out] out_prob_sum    Optional pointer (may be NULL) receiving sum(p_i).
 * @param[out] out_implied_sum Optional pointer (may be NULL) receiving harmonic sum sum(1 / d_i).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_simplex_to_odds(
    const double* probs,
    size_t count,
    double tolerance,
    wheel_fair_odds_t* out_odds,
    double* out_prob_sum,
    double* out_implied_sum) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Strictly Proper Multi-Class Calibration Scoring Rules (PDF Section 2.6)    */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes Glenn Brier's (1950) Multi-Class Brier Score in [0, 2]:
 *        BS_multi = (1 / M) * sum_{t=1}^M sum_{i=1}^n (p_{t,i} - o_{t,i})^2.
 *
 * Note: For n = 2 binary events, BS_multi is exactly 2x the single-event binary
 * Brier score (`wheel_math_brier_binary`).
 *
 * @param[in]  probs_flat    Row-major matrix [num_events x num_classes] of forecast probabilities in [0, 1].
 * @param[in]  outcomes_flat Row-major matrix [num_events x num_classes] of one-hot outcomes in {0, 1}.
 * @param[in]  num_events    Number of resolved events M (must be >= 1).
 * @param[in]  num_classes   Number of outcome classes n (must be >= 2).
 * @param[out] out_brier     Caller-allocated pointer receiving BS_multi in [0, 2].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_brier_multi(
    const double* probs_flat,
    const double* outcomes_flat,
    size_t num_events,
    size_t num_classes,
    double* out_brier) WHEEL_NOEXCEPT;

/**
 * @brief Computes the single-event Binary Brier Score in [0, 1]:
 *        BS_binary = (1 / M) * sum_{t=1}^M (p_t - o_t)^2.
 *
 * @param[in]  probs      Array of `num_events` binary forecast probabilities in [0, 1].
 * @param[in]  outcomes   Array of `num_events` binary realizations in {0.0, 1.0}.
 * @param[in]  num_events Number of resolved events M (must be >= 1).
 * @param[out] out_brier  Caller-allocated pointer receiving BS_binary in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_brier_binary(
    const double* probs,
    const double* outcomes,
    size_t num_events,
    double* out_brier) WHEEL_NOEXCEPT;

/**
 * @brief Computes Categorical Log-Loss (cross-entropy in nats) in [0, +inf):
 *        L_log = -(1 / M) * sum_{t=1}^M sum_{i=1}^n o_{t,i} * ln(p_{t,i}).
 *
 * If `min_prob_clamp == 0.0` and a realized class has p_{t,i*} == 0.0, returns
 * `WHEEL_ERR_DOMAIN` (representing +inf divergence). Otherwise clamps probabilities
 * below `min_prob_clamp` before taking the logarithm.
 *
 * @param[in]  probs_flat     Row-major matrix [num_events x num_classes] of probabilities in [0, 1].
 * @param[in]  outcomes_flat  Row-major matrix [num_events x num_classes] of one-hot outcomes in {0, 1}.
 * @param[in]  num_events     Number of resolved events M (must be >= 1).
 * @param[in]  num_classes    Number of outcome classes n (must be >= 2).
 * @param[in]  min_prob_clamp Non-negative clamp floor in [0, 0.5) (0.0 disables clamping).
 * @param[out] out_log_loss   Caller-allocated pointer receiving L_log in nats.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_log_loss(
    const double* probs_flat,
    const double* outcomes_flat,
    size_t num_events,
    size_t num_classes,
    double min_prob_clamp,
    double* out_log_loss) WHEEL_NOEXCEPT;

/**
 * @brief Computes the exact closed-form Continuous Ranked Probability Score (CRPS)
 *        for a Gaussian predictive distribution N(mean, stddev^2) against scalar `observation`.
 *
 * Formula (PDF p. 34): CRPS = sigma * [z * (2*Phi(z) - 1) + 2*phi(z) - 1/sqrt(pi)]
 * where z = (observation - mean) / stddev.
 *
 * @param[in]  mean        Predictive Gaussian mean mu.
 * @param[in]  stddev      Predictive Gaussian standard deviation sigma > 0.
 * @param[in]  observation Realized scalar outcome y_obs.
 * @param[out] out_crps    Caller-allocated pointer receiving CRPS >= 0 (in native units of y_obs).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_crps_gaussian(
    double mean,
    double stddev,
    double observation,
    double* out_crps) WHEEL_NOEXCEPT;

/**
 * @brief Numerically evaluates CRPS = integral (F(z) - 1{z >= y_obs})^2 dz from a
 *        tabulated continuous predictive CDF grid using exact piecewise-linear integration
 *        split at `observation`.
 *
 * Splitting the integral cleanly at `observation` avoids step-discontinuity ringing
 * while remaining exact for piecewise-linear CDF approximations.
 *
 * @param[in]  grid_z      Strictly increasing finite grid coordinates of length `grid_count` (>= 2).
 * @param[in]  cdf_values  Non-decreasing CDF values F(grid_z[k]) in [0, 1] of length `grid_count`.
 * @param[in]  grid_count  Number of grid points (must be >= 2).
 * @param[in]  observation Realized scalar outcome y_obs (finite).
 * @param[out] out_crps    Caller-allocated pointer receiving CRPS >= 0.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_crps_from_cdf_grid(
    const double* grid_z,
    const double* cdf_values,
    size_t grid_count,
    double observation,
    double* out_crps) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
