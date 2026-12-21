/**
 * @file weather_counts.h
 * @brief Weather, climate extremes, discrete event count brackets, and competing-risks
 *        milestone deadline models (PDF Section 2.5, pp. 28-32).
 *
 * @section overview Mathematical Specification (PDF Section 2.5)
 * Implements three model families covering meteorological markets, count ladders,
 * and competing completion deadlines:
 *
 * @verbatim
 *   1. Weather & Climate Models:
 *      - Gaussian EMOS (Gneiting et al. 2005) with +/-0.5 deg integer-rounding bounds
 *      - Bayesian Model Averaging (BMA) normal mixture for multimodal weather regimes
 *      - Zero-Inflated Gamma (ZIG) & Scheuerer-Hamill Censored Shifted Gamma (CSG)
 *      - Fisher-Tippett Generalized Extreme Value (GEV: Gumbel / Frechet / Reversed Weibull)
 *
 *   2. Discrete Event Count Brackets (partitioning N_0 at integer upper bounds):
 *      - Inhomogeneous Poisson (exact regularized upper incomplete gamma Q(d+1, Lambda))
 *      - Negative Binomial (exact regularized incomplete beta I_{r/(r+mu)}(r, d+1))
 *      - Conway-Maxwell-Poisson (CMP) with log-space normalizing constant Z(theta, eta)
 *
 *   3. Milestone Survival & Competing-Risks Deadlines:
 *      - Weibull conditional completion probability P(T_ev <= T | T_ev > t_0)
 *      - K-way Competing-Risks Cumulative Incidence Functions (CIF_1 .. CIF_K, p_none) in Delta^K
 * @endverbatim
 *
 * @section guarantees Numerical Stability & Thread-Safety
 * - GEV smoothly transitions to the Gumbel limit for |xi| < 1e-8 and clamps exact
 *   Frechet/Reversed-Weibull support boundaries.
 * - CMP explicitly rejects the divergent regime (eta == 0 and theta >= 1) and computes
 *   ln Z(theta, eta) in max-shifted log-space.
 * - Competing-Risks CIF eliminates integrable endpoint singularities at u -> 0+ when
 *   0 < k_j < 1 via the smooth substitution u = T * s^(1 / k_min) before 61-point
 *   adaptive Gauss-Kronrod quadrature.
 * - All functions are pure, stateless, thread-safe, and `noexcept` at the C ABI.
 */

#pragma once

#include "wheel_math/abi.h"

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* -------------------------------------------------------------------------- */
/* Weather & Climate Range Models (PDF Section 2.5, pp. 28-30)                */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes Gaussian EMOS (Gneiting et al. 2005) daily temperature bracket probabilities
 *        incorporating exact +/-0.5 degree integer-rounding continuity bounds (PDF p. 28).
 *
 * Given strictly increasing integer upper bounds U_0 < U_1 < ... < U_{k-2}, produces k
 * mutually exclusive probabilities for (-inf, U_0 + 0.5], (U_0 + 0.5, U_1 + 0.5], ...,
 * (U_{k-2} + 0.5, +inf).
 *
 * @param[in]  ensemble_forecasts     Array of `num_members` NWP ensemble member forecasts X_r.
 * @param[in]  member_weights         Optional (nullable) array of `num_members` non-negative weights b_r;
 *                                    if NULL, uses exchangeable uniform weight 1 / num_members.
 * @param[in]  num_members            Number of ensemble members m (>= 1).
 * @param[in]  bias_a                 EMOS additive bias intercept a (finite).
 * @param[in]  spread_c               EMOS baseline variance intercept c >= 0 (c + d * S^2 must be > 0).
 * @param[in]  spread_d               EMOS ensemble-variance inflation slope d >= 0.
 * @param[in]  upper_bounds_inclusive Strictly increasing integer upper bounds U_j (`num_upper_bounds >= 1`).
 * @param[in]  num_upper_bounds       Number of interior upper bounds (produces `num_upper_bounds + 1` brackets).
 * @param[out] out_probs              Caller-allocated array of length `num_upper_bounds + 1`.
 * @param[out] out_emos_mean          Optional (nullable) pointer receiving calibrated EMOS mean mu_e.
 * @param[out] out_emos_stddev        Optional (nullable) pointer receiving calibrated EMOS stddev sigma_e.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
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
    double* out_emos_stddev) WHEEL_NOEXCEPT;

/**
 * @brief Computes Raftery et al.'s Bayesian Model Averaging (BMA) normal mixture bracket
 *        probabilities for multimodal temperature regimes (PDF p. 30).
 *
 * @param[in]  component_means   Array of `num_components` bias-corrected component means (a_r + b_r * X_r).
 * @param[in]  component_weights Array of `num_components` positive weights (normalized automatically).
 * @param[in]  num_components    Number of mixture components (>= 1).
 * @param[in]  common_stddev     Shared component standard deviation sigma > 0.
 * @param[in]  boundaries        Strictly increasing interior bracket bounds.
 * @param[in]  num_boundaries    Number of interior boundaries (>= 1).
 * @param[in]  boundary_shift    Optional rounding shift added to every boundary (e.g., +0.5 for integer uppers).
 * @param[out] out_probs         Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_bma_normal_mixture_brackets(
    const double* component_means,
    const double* component_weights,
    size_t num_components,
    double common_stddev,
    const double* boundaries,
    size_t num_boundaries,
    double boundary_shift,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates the Zero-Inflated Gamma (ZIG) precipitation CDF (PDF p. 29):
 *        F_ZIG(y) = 0 (y < 0), q_0 + (1 - q_0) * gamma_p(alpha, y / beta) (y >= 0).
 *
 * @param[in]  y           Precipitation total (finite).
 * @param[in]  dry_mass_q0 Dry-period point mass q_0 in [0, 1).
 * @param[in]  shape_alpha Gamma shape parameter alpha > 0.
 * @param[in]  scale_beta  Gamma scale parameter beta > 0.
 * @param[out] out_cdf     Caller-allocated pointer receiving F_ZIG(y) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_zig_cdf(
    double y,
    double dry_mass_q0,
    double shape_alpha,
    double scale_beta,
    double* out_cdf) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates Scheuerer & Hamill's (2015) Censored Shifted Gamma (CSG) EMOS
 *        precipitation CDF (PDF p. 29): F_CSG(y) = 0 (y < 0), gamma_p(kappa, (y + delta) / theta) (y >= 0).
 *
 * @param[in]  y           Precipitation total (finite).
 * @param[in]  shape_kappa Gamma shape parameter kappa > 0.
 * @param[in]  scale_theta Gamma scale parameter theta > 0.
 * @param[in]  shift_delta Leftward censoring shift delta >= 0.
 * @param[out] out_cdf     Caller-allocated pointer receiving F_CSG(y) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_csg_cdf(
    double y,
    double shape_kappa,
    double scale_theta,
    double shift_delta,
    double* out_cdf) WHEEL_NOEXCEPT;

/**
 * @brief Evaluates the Fisher-Tippett Generalized Extreme Value (GEV) CDF for block maxima
 *        (Gumbel xi = 0, heavy-tailed Frechet xi > 0, upper-bounded Reversed Weibull xi < 0; PDF p. 29).
 *
 * @param[in]  y           Evaluation point (finite).
 * @param[in]  location_mu Location parameter mu (finite).
 * @param[in]  scale_sigma Scale parameter sigma > 0.
 * @param[in]  shape_xi    Tail shape parameter xi (finite).
 * @param[out] out_cdf     Caller-allocated pointer receiving F_GEV(y) in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gev_cdf(
    double y,
    double location_mu,
    double scale_sigma,
    double shape_xi,
    double* out_cdf) WHEEL_NOEXCEPT;

/**
 * @brief Partitions a GEV distribution into `num_boundaries + 1` contiguous brackets.
 *
 * @param[in]  location_mu    Location parameter mu (finite).
 * @param[in]  scale_sigma    Scale parameter sigma > 0.
 * @param[in]  shape_xi       Tail shape parameter xi (finite).
 * @param[in]  boundaries     Strictly increasing interior boundaries.
 * @param[in]  num_boundaries Number of interior boundaries (>= 1).
 * @param[out] out_probs      Caller-allocated array of length `num_boundaries + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_gev_brackets(
    double location_mu,
    double scale_sigma,
    double shape_xi,
    const double* boundaries,
    size_t num_boundaries,
    double* out_probs) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Discrete Event Count Brackets (PDF Section 2.5, pp. 30-31)                 */
/* -------------------------------------------------------------------------- */

/**
 * @brief Partitions an Inhomogeneous Poisson count N_T ~ Poisson(integrated_rate) into
 *        `num_upper_bounds + 1` contiguous integer brackets [0, d_0], [d_0 + 1, d_1], ..., [d_{k-2} + 1, +inf).
 *
 * @param[in]  integrated_rate        Integrated arrival rate Lambda(T) > 0.
 * @param[in]  upper_bounds_inclusive Strictly increasing non-negative integer upper bounds d_j.
 * @param[in]  num_upper_bounds       Number of upper bounds (>= 1).
 * @param[out] out_probs              Caller-allocated array of length `num_upper_bounds + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_poisson_count_brackets(
    double integrated_rate,
    const uint32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Partitions an overdispersed Negative Binomial count N_T ~ NB(mean, dispersion_r) into
 *        `num_upper_bounds + 1` contiguous integer brackets (PDF pp. 30-31).
 *
 * @param[in]  mean                   Mean event count mu > 0.
 * @param[in]  dispersion_r           Inverse-dispersion parameter r > 0 (Var = mu + mu^2 / r).
 * @param[in]  upper_bounds_inclusive Strictly increasing non-negative integer upper bounds d_j.
 * @param[in]  num_upper_bounds       Number of upper bounds (>= 1).
 * @param[out] out_probs              Caller-allocated array of length `num_upper_bounds + 1`.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_negbin_count_brackets(
    double mean,
    double dispersion_r,
    const uint32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs) WHEEL_NOEXCEPT;

/**
 * @brief Partitions a Conway-Maxwell-Poisson (CMP) count N_T ~ CMP(theta, dispersion_eta) into
 *        `num_upper_bounds + 1` contiguous integer brackets (PDF pp. 30-31).
 *
 * Supports equi-dispersion (eta = 1, Poisson), overdispersion (eta < 1), and underdispersion (eta > 1).
 * Rejects the divergent case (eta == 0 and theta >= 1) with `WHEEL_ERR_DOMAIN`.
 *
 * @param[in]  theta                  Location rate parameter theta > 0.
 * @param[in]  dispersion_eta         Dispersion exponent eta >= 0.
 * @param[in]  upper_bounds_inclusive Strictly increasing non-negative integer upper bounds d_j.
 * @param[in]  num_upper_bounds       Number of upper bounds (>= 1).
 * @param[out] out_probs              Caller-allocated array of length `num_upper_bounds + 1`.
 * @param[out] out_log_z              Optional (nullable) pointer receiving ln Z(theta, eta).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`,
 *         `WHEEL_ERR_DOMAIN`, or `WHEEL_ERR_NON_CONVERGENT`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_cmp_count_brackets(
    double theta,
    double dispersion_eta,
    const uint32_t* upper_bounds_inclusive,
    size_t num_upper_bounds,
    double* out_probs,
    double* out_log_z) WHEEL_NOEXCEPT;

/* -------------------------------------------------------------------------- */
/* Milestone Survival & Competing-Risks Deadlines (PDF Section 2.5, pp. 30-32)*/
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes conditional completion probability P(T_ev <= deadline_t | T_ev > elapsed_t0)
 *        for a single milestone governed by a Weibull(scale_lambda, shape_k) hazard (PDF p. 31).
 *
 * @param[in]  scale_lambda   Weibull time scale lambda > 0.
 * @param[in]  shape_k        Weibull hazard shape k > 0 (k > 1 aging, k = 1 exponential, k < 1 decaying).
 * @param[in]  elapsed_t0     Elapsed non-occurrence time t_0 >= 0.
 * @param[in]  deadline_t     Contract deadline T > elapsed_t0.
 * @param[out] out_prob_occur Caller-allocated pointer receiving conditional completion probability in [0, 1].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_weibull_conditional_completion(
    double scale_lambda,
    double shape_k,
    double elapsed_t0,
    double deadline_t,
    double* out_prob_occur) WHEEL_NOEXCEPT;

/**
 * @brief Computes exact K-way Competing-Risks Cumulative Incidence Functions (CIF_1 .. CIF_K)
 *        plus p_none(T) on the simplex Delta^K for K competing Weibull milestones racing against
 *        deadline T (PDF pp. 31-32).
 *
 * `out_probs` must have length `num_milestones + 1`: indices `0 .. num_milestones - 1` receive
 * `CIF_j(T)` ("Milestone j occurs first by T") and index `num_milestones` receives
 * `p_none(T) = exp(-H_tot(T))` ("None occurs by T").
 *
 * @param[in]  scales_lambda  Array of `num_milestones` Weibull time scales lambda_j > 0.
 * @param[in]  shapes_k       Array of `num_milestones` Weibull hazard shapes k_j > 0.
 * @param[in]  num_milestones Number of competing milestones K (>= 1).
 * @param[in]  deadline_t     Contract deadline T > 0.
 * @param[out] out_probs      Caller-allocated array of length `num_milestones + 1` in Delta^K.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_competing_risks_cif(
    const double* scales_lambda,
    const double* shapes_k,
    size_t num_milestones,
    double deadline_t,
    double* out_probs) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
