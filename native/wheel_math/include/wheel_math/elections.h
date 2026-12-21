/**
 * @file elections.h
 * @brief Election, polling, voter-choice, and correlated multi-race hierarchical models
 *        (PDF Section 2.2, pp. 14-18 & Worked Example Section 3.3, pp. 38-41).
 *
 * @section overview Mathematical Specification (PDF Sections 2.2 & 3.3)
 * Implements three complementary election modeling tiers:
 *
 * @verbatim
 *   1. Voter Choice (MNL / McFadden Conditional Logit):
 *      V_ij --[ Shifted LSE Softmax ]--> P_ij --[ Weighted Sum w_i ]--> E[theta_j]
 *
 *   2. Single-Race Dirichlet-Multinomial Conjugate Polling (n >= 2):
 *      (n_raw, CV(w), mult) --[ Kish Deff_K & D_tot ]--> N_eff = n_raw / D_tot
 *      (alpha_0, N_eff * s_hat) --> Dirichlet(alpha')
 *        - n = 2: exact 1 - I_{0.5}(alpha'_1, alpha'_2)
 *        - n = 3: exact 1D conditional Beta Gauss-Kronrod quadrature on [1/3, 1/2]
 *        - n > 3: deterministic seeded Gamma-Dirichlet simplex integration
 *
 *   3. Correlated Multi-Race Hierarchical Simulator (S states/districts):
 *      Sigma_0 = L * L^T (Cholesky)
 *      xi = L * z  (MVN)  or  xi = (L * z) / sqrt(W / nu)  (Multivariate Student-t)
 *      E = sum_s e_s * 1{mu_s + xi_s > 0} --> P(E >= E_maj), E[E], SD(E)
 * @endverbatim
 *
 * @section guarantees Numerical Stability, Determinism & Thread-Safety
 * - All random simulation entry points use a local per-call `xoshiro256**` PRNG
 *   seeded via `SplitMix64` — zero global mutable state, 100% thread-safe, and
 *   bit-reproducible for identical seeds.
 * - Covariance / scale matrices are strictly validated for symmetry and positive
 *   definiteness via Cholesky factorization (`WHEEL_ERR_NOT_POSITIVE_DEFINITE`).
 * - Simulation draw counts and state counts are bounded to prevent accidental OOM/DoS.
 */

#ifndef WHEEL_MATH_ELECTIONS_H
#define WHEEL_MATH_ELECTIONS_H

#include "wheel_math/abi.h"

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Summary diagnostics for a Dirichlet-Multinomial conjugate poll update (PDF Section 3.3).
 */
typedef struct wheel_dirichlet_poll_summary_t {
    /** Leslie Kish's unequal-weighting design effect Deff_K = 1 + CV(w)^2. */
    double deff_kish;
    /** Total variance inflation divisor D_tot = Deff_K * cluster_and_ns_multiplier. */
    double total_variance_divisor;
    /** Effective sample size N_eff = raw_sample_size / D_tot. */
    double effective_sample_size;
    /** Total posterior Dirichlet concentration alpha'_sum = sum_k alpha'_k. */
    double posterior_alpha_sum;
} wheel_dirichlet_poll_summary_t;

/**
 * @brief Summary output for a correlated multi-race (MVN or Multivariate Student-t) election simulation.
 */
typedef struct wheel_multi_race_sim_result_t {
    /** Estimated probability of reaching or exceeding `majority_threshold` electoral votes / seats. */
    double majority_win_prob;
    /** Simulated expected electoral vote / seat total E[E]. */
    double expected_electoral_votes;
    /** Simulated standard deviation SD(E) computed via Welford's online algorithm. */
    double stddev_electoral_votes;
    /** Binomial Monte Carlo standard error sqrt(p * (1 - p) / num_simulations) of `majority_win_prob`. */
    double mc_standard_error;
} wheel_multi_race_sim_result_t;

/* -------------------------------------------------------------------------- */
/* Multinomial & McFadden Conditional Logit (PDF Section 2.2, pp. 14-15)      */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes weighted aggregate expected vote shares theta_j = sum_i w_i * P_ij
 *        from a row-major voter utility matrix V_ij = x_i^T beta_j + z_ij^T gamma.
 *
 * Voter weights `voter_weights` must be strictly positive and are normalized automatically
 * if their sum differs from 1.0.
 *
 * @param[in]  utilities_flat Row-major matrix [num_voters x num_candidates] of finite utilities V_ij.
 * @param[in]  voter_weights  Array of `num_voters` strictly positive finite weights w_i > 0.
 * @param[in]  num_voters     Number of electorate respondents/strata N (>= 1).
 * @param[in]  num_candidates Number of competing candidates n (>= 2).
 * @param[out] out_shares     Caller-allocated array of length `num_candidates` receiving E[theta_j].
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_mnl_aggregate_shares(
    const double* utilities_flat,
    const double* voter_weights,
    size_t num_voters,
    size_t num_candidates,
    double* out_shares);

/* -------------------------------------------------------------------------- */
/* Dirichlet-Multinomial Conjugate Polling & Plurality Win (PDF §§2.2 & 3.3)  */
/* -------------------------------------------------------------------------- */

/**
 * @brief Computes Leslie Kish's (1965) unequal-weighting design effect directly from
 *        respondent survey weights: Deff_K = (n * sum w_r^2) / (sum w_r)^2 = 1 + CV(w)^2.
 *
 * @param[in]  weights    Array of `count` strictly positive finite respondent weights.
 * @param[in]  count      Number of respondents (must be >= 1).
 * @param[out] out_deff_k Caller-allocated pointer receiving Deff_K >= 1.0.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_kish_design_effect(
    const double* weights,
    size_t count,
    double* out_deff_k);

/**
 * @brief Performs a conjugate Dirichlet-Multinomial poll update with Kish + non-sampling
 *        variance deflation (PDF Section 2.2, pp. 15-17 & Section 3.3, pp. 38-40).
 *
 * @param[in]  prior_alphas              Prior pseudocounts alpha_0j > 0 (length `num_candidates`).
 * @param[in]  poll_shares               Weighted poll shares s_hat_j >= 0 summing to 1 (length `num_candidates`).
 * @param[in]  num_candidates            Number of candidates n (>= 2).
 * @param[in]  raw_sample_size           Raw poll respondent count n_raw > 0.
 * @param[in]  weight_cv                 Empirical coefficient of variation of survey weights CV(w) >= 0.
 * @param[in]  cluster_and_ns_multiplier Combined cluster and non-sampling excess-variance multiplier (>= 1.0).
 * @param[out] out_summary               Caller-allocated summary struct (Deff_K, D_tot, N_eff, alpha'_sum).
 * @param[out] out_posterior_alphas      Caller-allocated array of length `num_candidates` receiving alpha'_j.
 * @param[out] out_expected_shares       Optional (nullable) array of length `num_candidates` receiving E[theta_j | y].
 * @param[out] out_marginal_sds          Optional (nullable) array of length `num_candidates` receiving SD(theta_j | y).
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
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
    double* out_marginal_sds);

/**
 * @brief Computes mutually exclusive plurality win probabilities p_j = P(theta_j > max_{k != j} theta_k)
 *        under a Dirichlet(alphas) posterior (PDF Section 2.2, p. 16 & Section 3.3, pp. 40-41).
 *
 * Dispatch strategy:
 * - `num_candidates == 2`: exact regularized incomplete beta `1 - I_{0.5}(alpha_1, alpha_2)`.
 * - `num_candidates == 3`: exact 1D conditional Beta Gauss-Kronrod quadrature on `[1/3, 1/2]`.
 * - `num_candidates > 3`: deterministic seeded Gamma-Dirichlet simulation with `mc_samples` draws.
 *
 * @param[in]  alphas         Strictly positive Dirichlet concentration parameters (length `num_candidates`).
 * @param[in]  num_candidates Number of candidates n (>= 2).
 * @param[in]  mc_samples     Monte Carlo sample count used only when `num_candidates > 3` (100 .. 2,000,000).
 * @param[in]  seed           Deterministic PRNG seed used only when `num_candidates > 3`.
 * @param[out] out_win_probs  Caller-allocated array of length `num_candidates` receiving plurality win simplex.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, or `WHEEL_ERR_DOMAIN`.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_dirichlet_plurality_win_probs(
    const double* alphas,
    size_t num_candidates,
    uint64_t mc_samples,
    uint64_t seed,
    double* out_win_probs);

/* -------------------------------------------------------------------------- */
/* Correlated Multi-Race Hierarchical Simulator (PDF Section 2.2, pp. 17-18)  */
/* -------------------------------------------------------------------------- */

/**
 * @brief Simulates Election-Day seat / electoral-vote totals and majority win probability
 *        under correlated Multivariate Normal (student_t_df == 0) or fat-tailed Multivariate
 *        Student-t (student_t_df > 0) state polling errors (PDF Section 2.2, pp. 17-18).
 *
 * @param[in]  state_logit_means    Array of `num_states` Election-Day latent logit means mu_s.
 * @param[in]  scale_matrix_flat    Row-major symmetric positive-definite scale matrix Sigma_0 [num_states x num_states].
 * @param[in]  electoral_weights    Array of `num_states` positive electoral vote / seat allocations e_s > 0.
 * @param[in]  num_states           Number of geographic races S (1 .. 512).
 * @param[in]  majority_threshold   Electoral vote / seat threshold E_maj (> 0) required to win majority.
 * @param[in]  student_t_df         Degrees of freedom nu: pass 0.0 for Gaussian MVN, or > 0.0 for Multivariate Student-t.
 * @param[in]  num_simulations      Number of Monte Carlo draws (100 .. 2,000,000).
 * @param[in]  seed                 Deterministic PRNG seed for bit-reproducible runs.
 * @param[out] out_result           Caller-allocated summary struct receiving P(E >= E_maj), E[E], SD(E), MC SE.
 * @param[out] out_state_win_probs  Optional (nullable) array of length `num_states` receiving per-state win probabilities.
 * @return `WHEEL_OK`, `WHEEL_ERR_NULL_POINTER`, `WHEEL_ERR_INVALID_ARGUMENT`, `WHEEL_ERR_DOMAIN`,
 *         or `WHEEL_ERR_NOT_POSITIVE_DEFINITE`.
 */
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
    double* out_state_win_probs);

#ifdef __cplusplus
} /* extern "C" */
#endif

#endif /* WHEEL_MATH_ELECTIONS_H */
