/**
 * @file assets.h
 * @brief Physical-measure (P) asset & commodity terminal price brackets and continuous/discrete
 *        first-passage barrier models (PDF Section 2.4, pp. 23-28).
 *
 * @section overview Mathematical Specification (PDF Section 2.4)
 * Implements end-of-period terminal price brackets and hit-before-deadline barrier markets
 * strictly under the physical probability measure P (never risk-neutral Q or tilted call weights):
 *
 * @verbatim
 *   1. End-of-Period Terminal Price Brackets (0 < b_1 < ... < b_{k-1}):
 *      - Physical GBM: ln(S_T / S_0) ~ N((mu - 0.5*sigma^2)*T, sigma^2*T)
 *      - Physical Merton Jump-Diffusion (1976): Poisson-weighted Gaussian mixture
 *        with physical weights exp(-lambda*T) * (lambda*T)^m / m!
 *
 *   2. Single-Barrier Hit-Before-Deadline (n = 2):
 *      - Inverse Gaussian / Reflection-Girsanov first-passage CDF
 *      - Broadie-Glasserman-Kou (1997) discrete monitoring shift:
 *        H_adj = H * exp(s * beta * sigma * sqrt(T / m)), beta = -zeta(1/2)/sqrt(2*pi)
 *      - Perpetual (T -> inf) drawdown/target touch probability
 *
 *   3. Three-Way Absorbing Double-Barrier First-Exit Simplex (n = 3, L < S_0 < U):
 *      - (p_upper_first, p_lower_first, p_neither) in Delta^2
 *      - Automatic regime switch:
 *          sigma^2 * T / l^2 >= 0.05  --> Kolmogorov Fourier sine series
 *          sigma^2 * T / l^2 <  0.05  --> Kunitomo-Ikeda (1992) method-of-images series
 * @endverbatim
 *
 * @section guarantees Numerical Stability & Thread-Safety
 * - Products `exp(A) * Phi(B)` are evaluated via the scaled complementary error function
 *   `erfcx` so large drift-to-variance ratios never overflow `exp()`.
 * - Hyperbolic ratios `exp(gamma*(l-x)) * sinh(gamma*x) / sinh(gamma*l)` are reformulated
 *   strictly using non-positive exponentials `exp(-|gamma|*...)` with smooth `gamma -> 0` limits.
 * - All functions are pure, stateless, thread-safe, and `noexcept` at the C ABI.
 */

#ifndef WHEEL_MATH_ASSETS_H
#define WHEEL_MATH_ASSETS_H

#include "wheel_math/abi.h"

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Analytical log-return cumulants for Merton's (1976) Jump-Diffusion model (PDF p. 24).
 */
typedef struct wheel_mjd_cumulants_t {
    /** Total log-return variance T * [sigma^2 + lambda * (mu_J^2 + delta_J^2)]. */
    double variance;
    /** Third cumulant lambda * T * (mu_J^3 + 3 * mu_J * delta_J^2). */
    double third_cumulant;
    /** Fourth cumulant lambda * T * (mu_J^4 + 6 * mu_J^2 * delta_J^2 + 3 * delta_J^4). */
    double fourth_cumulant;
    /** Expected relative jump size kappa = exp(mu_J + 0.5 * delta_J^2) - 1. */
    double expected_rel_jump_kappa;
} wheel_mjd_cumulants_t;

/**
 * @brief Three-way absorbing double-barrier first-exit probability simplex in Delta^2 (PDF pp. 25-27).
 */
typedef struct wheel_double_barrier_result_t {
    /** Probability of hitting upper barrier U before lower barrier L by time T. */
    double prob_upper_first;
    /** Probability of hitting lower barrier L before upper barrier U by time T. */
    double prob_lower_first;
    /** Probability of staying strictly inside (L, U) through time T. */
    double prob_neither;
} wheel_double_barrier_result_t;

/* -------------------------------------------------------------------------- */
/* End-of-Period Terminal Price Brackets (PDF Section 2.4, pp. 23-24)         */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes exact terminal price bracket probabilities under physical-measure GBM
 *        across `num_boundaries + 1` contiguous brackets partitioning (0, +inf).
 *
 * @param[in]  spot           Current asset price S_0 > 0.
 * @param[in]  physical_drift Annualized physical expected return mu (E[S_T] = S_0 * exp(mu * T)).
 * @param[in]  volatility     Annualized continuous diffusive volatility sigma > 0.
 * @param[in]  horizon        Time to expiration T > 0 (in years).
 * @param[in]  boundaries     Strictly positive, strictly increasing interior price boundaries.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gbm_terminal_brackets(
    double spot,
    double physical_drift,
    double volatility,
    double horizon,
    const double* boundaries,
    size_t num_boundaries,
    double* out_probs);

/**
 * @brief Computes terminal price bracket probabilities under physical-measure Merton (1976)
 *        Jump-Diffusion as a Poisson-weighted Gaussian mixture (PDF p. 24).
 *
 * Reduces identically to physical GBM when `jump_intensity == 0.0`.
 *
 * @param[in]  spot           Current asset price S_0 > 0.
 * @param[in]  physical_drift Annualized physical expected return mu.
 * @param[in]  volatility     Annualized continuous diffusive volatility sigma > 0.
 * @param[in]  horizon        Time to expiration T > 0 (in years).
 * @param[in]  jump_intensity Annualized Poisson jump arrival rate lambda >= 0.
 * @param[in]  jump_mean_log  Mean of log-jump multiplier mu_J (finite).
 * @param[in]  jump_vol_log   Standard deviation of log-jump multiplier delta_J >= 0.
 * @param[in]  boundaries     Strictly positive, strictly increasing interior price boundaries.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @param[out] out_cumulants  Optional (nullable) struct receiving analytical log-return cumulants.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`,
 *         `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NON_CONVERGENT`.
 */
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
    wheel_mjd_cumulants_t* out_cumulants);

/* -------------------------------------------------------------------------- */
/* First-Passage Barrier Models (PDF Section 2.4, pp. 25-28)                  */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes the binary single-barrier hit-before-deadline probability P(tau_H <= T)
 *        using the Inverse Gaussian / Reflection-Girsanov CDF with optional Broadie-Glasserman-Kou
 *        (1997) discrete-monitoring continuity correction.
 *
 * Pass `monitoring_steps = 0` for continuous monitoring, or `m >= 1` for `m` discrete oracle
 * checks separated by `Delta t = T / m`.
 *
 * @param[in]  spot             Current asset price S_0 > 0.
 * @param[in]  barrier          Target price barrier H > 0 (`H != spot`).
 * @param[in]  physical_drift   Annualized physical expected return mu.
 * @param[in]  volatility       Annualized volatility sigma > 0.
 * @param[in]  horizon          Time horizon T > 0 (in years).
 * @param[in]  monitoring_steps 0 for continuous monitoring, or m >= 1 discrete timestamps.
 * @param[out] out_touch_prob   Caller-allocated pointer receiving P(tau_H <= T) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_single_barrier_touch_prob(
    double spot,
    double barrier,
    double physical_drift,
    double volatility,
    double horizon,
    uint32_t monitoring_steps,
    double* out_touch_prob);

/**
 * @brief Computes the perpetual (T -> +inf) single-barrier touch probability using exact
 *        log-drift mu_tilde = mu - 0.5 * sigma^2 (PDF pp. 27-28).
 *
 * Equals 1.0 when log-drift points toward the barrier (`s * mu_tilde >= 0`), and
 * `exp(2 * mu_tilde * ln(H / S_0) / sigma^2)` when drift points away (`s * mu_tilde < 0`).
 *
 * @param[in]  spot           Current asset price S_0 > 0.
 * @param[in]  barrier        Target price barrier H > 0 (`H != spot`).
 * @param[in]  physical_drift Annualized physical expected return mu.
 * @param[in]  volatility     Annualized volatility sigma > 0.
 * @param[out] out_touch_prob Caller-allocated pointer receiving perpetual touch probability in (0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_single_barrier_perpetual_touch_prob(
    double spot,
    double barrier,
    double physical_drift,
    double volatility,
    double* out_touch_prob);

/**
 * @brief Computes the exact 3-way absorbing double-barrier first-exit simplex
 *        (Hit Upper First, Hit Lower First, Touch Neither) for `0 < lower < spot < upper`
 *        with optional BGK discrete monitoring shift (PDF pp. 25-28).
 *
 * Automatically switches between the Kolmogorov Fourier sine series (`sigma^2 * T / l^2 >= 0.05`)
 * and the Kunitomo-Ikeda (1992) method-of-images series (`sigma^2 * T / l^2 < 0.05`).
 *
 * @param[in]  spot             Current asset price S_0 (`lower_barrier < spot < upper_barrier`).
 * @param[in]  lower_barrier    Lower absorbing barrier L > 0.
 * @param[in]  upper_barrier    Upper absorbing barrier U > spot.
 * @param[in]  physical_drift   Annualized physical expected return mu.
 * @param[in]  volatility       Annualized volatility sigma > 0.
 * @param[in]  horizon          Time horizon T > 0 (in years).
 * @param[in]  monitoring_steps 0 for continuous monitoring, or m >= 1 discrete timestamps.
 * @param[out] out_result       Caller-allocated struct receiving (p_upper, p_lower, p_neither) in Delta^2.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, `WHEEL_ERR_DOMAIN`,
 *         or `WHEEL_ERR_NON_CONVERGENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_double_barrier_first_exit(
    double spot,
    double lower_barrier,
    double upper_barrier,
    double physical_drift,
    double volatility,
    double horizon,
    uint32_t monitoring_steps,
    wheel_double_barrier_result_t* out_result);

#ifdef __cplusplus
} /* extern "C" */
#endif

#endif /* WHEEL_MATH_ASSETS_H */
