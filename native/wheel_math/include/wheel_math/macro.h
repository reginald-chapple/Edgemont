/**
 * @file macro.h
 * @brief Macroeconomics, central bank policy rate decisions, and continuous indicator
 *        range-ladder models (PDF Section 2.3, pp. 18-23 & Worked Example Section 3.2, pp. 36-38).
 *
 * @section overview Mathematical Specification (PDF Sections 2.3 & 3.2)
 * Implements discrete ordered response models for central bank meetings and four
 * parametric continuous CDF families for macroeconomic range-ladder contracts
 * (CPI inflation, payrolls, GDP):
 *
 * @verbatim
 *   1. Discrete Policy Rate Decisions (n = k >= 3 ordered moves):
 *      y*_t = eta + sigma_t * eps_t  sliced at tau_1 < ... < tau_{k-1}
 *        - Ordered Probit (eps ~ N(0,1)) & Ordered Logit (eps ~ Logistic(0,1))
 *        - Hamilton-Jorda (2002) Two-Stage Marked Point Process:
 *          p_hold = 1 - h_t,  p_j = h_t * P_OrderedProbit(Y_t = s_j | x_t = 1)
 *
 *   2. Continuous Indicator Range Ladders (n = k >= 2 contiguous brackets):
 *      p_j = F_Y(b_j + shift) - F_Y(a_j + shift), telescoping sum == 1.0
 *        - Gaussian CDF
 *        - Azzalini (1985) Skew-Normal CDF (Owen's T + moment-matching helper)
 *        - Location-Scale Student-t CDF (regularized incomplete beta)
 *        - Azzalini-Capitanio (2003) Skewed-t ("Vulnerable Growth") CDF
 *          via tangent-mapped adaptive 61-point Gauss-Kronrod quadrature
 * @endverbatim
 *
 * @section guarantees Numerical Stability & Thread-Safety
 * - Cutpoints and interior bracket boundaries are strictly validated to be finite
 *   and strictly increasing (`b[0] < b[1] < ...`).
 * - Skewed-t integrates the shorter tail (`(-inf, z]` for z <= 0, `[z, +inf)` for z > 0)
 *   under the smooth bounded substitution `u = tan(theta)` so both tails retain high
 *   relative precision without domain truncation.
 * - All functions are pure, stateless, thread-safe, and `noexcept` at the C ABI.
 */

#pragma once

#include "wheel_math/abi.h"

#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/* -------------------------------------------------------------------------- */
/* Discrete Policy Rate Models (PDF Sections 2.3 & 3.2)                       */
/* -------------------------------------------------------------------------- */

/**
 * @brief Evaluates Ordered Probit probabilities across `num_cutpoints + 1` ordered brackets
 *        (PDF Section 2.3, p. 19 & Section 3.2, pp. 36-38).
 *
 * Pass `error_scale = 1.0` for standard homoskedastic Ordered Probit, or a positive
 * heteroskedastic scale `sigma_t = exp(z_{t-1}^T gamma) > 0` for high-uncertainty regimes.
 *
 * @param[in]  latent_index  Deterministic latent policy index eta = x_{t-1}^T beta (finite).
 * @param[in]  error_scale   Positive error scale sigma_t > 0 (1.0 for homoskedastic).
 * @param[in]  cutpoints     Strictly increasing finite cutpoints tau_1 < ... < tau_{k-1} (`num_cutpoints >= 1`).
 * @param[in]  num_cutpoints Number of cutpoints (k - 1 >= 1).
 * @param[out] out_probs     Caller-allocated array of length `num_cutpoints + 1` receiving simplex probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ordered_probit(
    double latent_index,
    double error_scale,
    const double* cutpoints,
    size_t num_cutpoints,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates Ordered Logit probabilities across `num_cutpoints + 1` ordered brackets
 *        using the logistic CDF Lambda(z) = 1 / (1 + exp(-z)) (PDF Section 2.3, p. 19).
 *
 * @param[in]  latent_index  Deterministic latent policy index eta (finite).
 * @param[in]  error_scale   Positive error scale sigma_t > 0 (1.0 for standard Ordered Logit).
 * @param[in]  cutpoints     Strictly increasing finite cutpoints (`num_cutpoints >= 1`).
 * @param[in]  num_cutpoints Number of cutpoints (k - 1 >= 1).
 * @param[out] out_probs     Caller-allocated array of length `num_cutpoints + 1` receiving simplex probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_ordered_logit(
    double latent_index,
    double error_scale,
    const double* cutpoints,
    size_t num_cutpoints,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates James Hamilton & Oscar Jorda's (2002) two-stage Marked Point Process
 *        combining an ACH binary move hazard `h_t` with conditional Ordered Probit over
 *        non-zero move sizes (PDF Section 2.3, p. 19).
 *
 * Output vector has length `num_active_cutpoints + 2`: `hold_index` receives `1 - move_hazard`,
 * while the remaining `num_active_cutpoints + 1` positions receive `move_hazard * P_active[j]`.
 *
 * @param[in]  move_hazard          Probability that any target rate change occurs h_t in [0, 1].
 * @param[in]  latent_index         Conditional latent index eta given a move occurs (finite).
 * @param[in]  error_scale          Positive conditional error scale (> 0, 1.0 standard).
 * @param[in]  active_cutpoints     Strictly increasing cutpoints partitioning non-zero moves (`>= 1`).
 * @param[in]  num_active_cutpoints Number of cutpoints over active moves (produces `num_active_cutpoints + 1` active moves).
 * @param[in]  hold_index           Output index (0 .. num_active_cutpoints + 1) where the 0-bps Hold outcome is inserted.
 * @param[out] out_probs            Caller-allocated array of length `num_active_cutpoints + 2`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_hamilton_jorda_mpp(
    double move_hazard,
    double latent_index,
    double error_scale,
    const double* active_cutpoints,
    size_t num_active_cutpoints,
    size_t hold_index,
    double* out_probs) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Continuous Macroeconomic Indicator Range Ladders (PDF Section 2.3)         */
/* -------------------------------------------------------------------------- */

/**
 * @brief Partitions a Gaussian predictive distribution N(mean, stddev^2) into
 *        `num_boundaries + 1` contiguous range brackets via telescoping CDF differencing.
 *
 * @param[in]  mean           Forecast mean mu (finite).
 * @param[in]  stddev         Forecast standard deviation sigma > 0.
 * @param[in]  boundaries     Strictly increasing interior bracket bounds b_1 < ... < b_{k-1}.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[in]  boundary_shift Optional agency rounding shift added to every boundary (0.0 for exact).
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gaussian_brackets(
    double mean,
    double stddev,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Solves Azzalini Skew-Normal moment-matching equations mapping consensus mean
 *        and standard deviation (mu_hat, sigma_hat) plus slant alpha into canonical
 *        location-scale parameters (xi, omega) (PDF Section 2.3, p. 23).
 *
 * @param[in]  target_mean       Desired distribution mean mu_hat (finite).
 * @param[in]  target_stddev     Desired distribution standard deviation sigma_hat > 0.
 * @param[in]  slant_alpha       Shape/slant parameter alpha in R (0 = symmetric Gaussian).
 * @param[out] out_location_xi   Caller-allocated pointer receiving location xi.
 * @param[out] out_scale_omega   Caller-allocated pointer receiving scale omega > 0.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skew_normal_moment_match(
    double target_mean,
    double target_stddev,
    double slant_alpha,
    double* out_location_xi,
    double* out_scale_omega) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates Adelchi Azzalini's (1985) Skew-Normal CDF using Owen's T-function:
 *        F_SN(y; xi, omega, alpha) = Phi((y - xi)/omega) - 2 * T((y - xi)/omega, alpha).
 *
 * @param[in]  y           Evaluation point (finite).
 * @param[in]  location_xi Location parameter xi (finite).
 * @param[in]  scale_omega Scale parameter omega > 0.
 * @param[in]  slant_alpha Shape/slant parameter alpha (finite).
 * @param[out] out_cdf     Caller-allocated pointer receiving F_SN(y) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skew_normal_cdf(
    double y,
    double location_xi,
    double scale_omega,
    double slant_alpha,
    double* out_cdf) WHEEL_NOEXCEPT;

/**
 * @brief Partitions an Azzalini Skew-Normal distribution into `num_boundaries + 1` contiguous brackets.
 *
 * @param[in]  location_xi    Location parameter xi (finite).
 * @param[in]  scale_omega    Scale parameter omega > 0.
 * @param[in]  slant_alpha    Shape/slant parameter alpha (finite).
 * @param[in]  boundaries     Strictly increasing interior bracket bounds.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[in]  boundary_shift Optional agency rounding shift added to every boundary.
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skew_normal_brackets(
    double location_xi,
    double scale_omega,
    double slant_alpha,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Partitions a Location-Scale Student-t distribution lst(location_mu, scale_s, df_nu)
 *        into `num_boundaries + 1` contiguous brackets (PDF Section 2.3, pp. 20, 22).
 *
 * @param[in]  location_mu    Location parameter mu (finite).
 * @param[in]  scale_s        Scale parameter s > 0.
 * @param[in]  df_nu          Degrees of freedom nu > 0.
 * @param[in]  boundaries     Strictly increasing interior bracket bounds.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[in]  boundary_shift Optional agency rounding shift added to every boundary.
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_student_t_brackets(
    double location_mu,
    double scale_s,
    double df_nu,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates the Azzalini-Capitanio (2003) Skewed-t ("Vulnerable Growth") CDF
 *        F_ST(y; xi, omega, alpha, nu) via adaptive Gauss-Kronrod quadrature (PDF p. 21).
 *
 * Reduces directly to Location-Scale Student-t when `slant_alpha == 0.0`.
 *
 * @param[in]  y           Evaluation point (finite).
 * @param[in]  location_xi Location parameter xi (finite).
 * @param[in]  scale_omega Scale parameter omega > 0.
 * @param[in]  slant_alpha Asymmetry/slant parameter alpha (finite).
 * @param[in]  df_nu       Tail degrees of freedom nu > 0.
 * @param[out] out_cdf     Caller-allocated pointer receiving F_ST(y) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skewed_t_cdf(
    double y,
    double location_xi,
    double scale_omega,
    double slant_alpha,
    double df_nu,
    double* out_cdf) WHEEL_NOEXCEPT;

/**
 * @brief Partitions an Azzalini-Capitanio Skewed-t distribution into `num_boundaries + 1` contiguous brackets.
 *
 * @param[in]  location_xi    Location parameter xi (finite).
 * @param[in]  scale_omega    Scale parameter omega > 0.
 * @param[in]  slant_alpha    Asymmetry/slant parameter alpha (finite).
 * @param[in]  df_nu          Tail degrees of freedom nu > 0.
 * @param[in]  boundaries     Strictly increasing interior bracket bounds.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[in]  boundary_shift Optional agency rounding shift added to every boundary.
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_skewed_t_brackets(
    double location_xi,
    double scale_omega,
    double slant_alpha,
    double df_nu,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
