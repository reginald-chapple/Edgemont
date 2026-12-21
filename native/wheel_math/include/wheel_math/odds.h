/**
 * @file odds.h
 * @brief Market microstructure, fee-adjusted quote extraction, overround removal,
 *        combinatorial coherence auditing, and uncertainty-penalized Kelly sizing.
 *
 * @section overview Mathematical Subsystem & Data Flow
 * Implements the prediction-market odds and capital-sizing layer alongside the
 * probability models in `wheel_math`:
 *
 * @verbatim
 *   [Raw Venue Quotes (bid, ask, fee_rate)]
 *          |
 *          +--> wheel_math_effective_bid_ask()
 *          |        (None / QuadraticVariance / FlatNotional / GrossWinnings)
 *          |
 *          +--> wheel_math_extract_implied_probabilities()
 *          |        (Multiplicative / Additive / Power / Shin -> Clamped Simplex)
 *          |
 *          +--> wheel_math_check_coherence()
 *          |        (MECE partition arb + NegRisk savings + strike monotonicity)
 *          |
 *          +--> wheel_math_baker_mchale_shrinkage() /
 *               wheel_math_smoczynski_tomkins_exact_kelly() /
 *               wheel_math_optimize_multi_outcome_kelly()
 *                   (Uncertainty-penalized BB-PGA over {f >= 0, sum f_i <= f_max})
 * @endverbatim
 *
 * @section guarantees Numerical Stability & Thread-Safety Guarantees
 * - All routines use Neumaier compensated summation to prevent catastrophic
 *   cancellation on multi-outcome books.
 * - Every hot-path routine operates exclusively on caller-owned arrays and
 *   caller-provided scratch buffers with zero dynamic heap allocations.
 * - All functions are stateless, re-entrant, and safe for concurrent invocation
 *   from ASP.NET Core `[LibraryImport]` threads on disjoint buffers.
 */

#pragma once

#include "wheel_math/abi.h"

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Exchange fee schedule model applied to raw `[0, 1]` binary quotes.
 */
typedef int32_t wheel_fee_model_t;

// NOLINTNEXTLINE(cppcoreguidelines-use-enum-class,performance-enum-size) -- C99 extern "C" ABI fee model constants paired with int32_t typedef
enum wheel_fee_model_code {
    /** Zero execution fee (resting makers or fee-waived series). */
    WHEEL_FEE_NONE = 0,
    /** Variance-scaled quadratic fee `theta * P * (1 - P)` (e.g., Kalshi, Polymarket CLOB V2). */
    WHEEL_FEE_QUADRATIC_VARIANCE = 1,
    /** Flat percentage of notional contract spend `theta * P`. */
    WHEEL_FEE_FLAT_NOTIONAL = 2,
    /** Percentage withheld from winning `$1.00` gross payout at settlement. */
    WHEEL_FEE_GROSS_WINNINGS = 3
};

/**
 * @brief Order-book reference price converted into implied probabilities.
 */
typedef int32_t wheel_quote_basis_t;

// NOLINTNEXTLINE(cppcoreguidelines-use-enum-class,performance-enum-size) -- C99 extern "C" ABI quote basis constants paired with int32_t typedef
enum wheel_quote_basis_code {
    /** Midpoint of fee-adjusted bid and ask: `0.5 * (b_eff + a_eff)`. */
    WHEEL_QUOTE_MID = 0,
    /** Fee-adjusted executable ask `a_eff` (all-in long entry cost). */
    WHEEL_QUOTE_EXECUTABLE_ASK = 1,
    /** Fee-adjusted executable bid `b_eff` (net long exit / NO complement). */
    WHEEL_QUOTE_EXECUTABLE_BID = 2
};

/**
 * @brief Multi-outcome overround (vig) removal method.
 */
typedef int32_t wheel_overround_method_t;

// NOLINTNEXTLINE(cppcoreguidelines-use-enum-class,performance-enum-size) -- C99 extern "C" ABI overround method constants paired with int32_t typedef
enum wheel_overround_method_code {
    /** Proportional normalization `p_i = q_i / Q`. */
    WHEEL_OVERROUND_MULTIPLICATIVE = 0,
    /** Equal deduction `p_i = q_i - (Q - 1) / n` (fails if any `p_i <= 0`). */
    WHEEL_OVERROUND_ADDITIVE = 1,
    /** Clarke power method `p_i = q_i^alpha` solving `sum_i q_i^alpha = 1`. */
    WHEEL_OVERROUND_POWER = 2,
    /** Shin (1993) insider-trading inversion solving `sum_i p_i(z) = 1`. */
    WHEEL_OVERROUND_SHIN = 3
};

/**
 * @brief Logical payoff topology linking `n` contracts in a book.
 */
typedef int32_t wheel_coherence_topology_t;

// NOLINTNEXTLINE(cppcoreguidelines-use-enum-class,performance-enum-size) -- C99 extern "C" ABI coherence topology constants paired with int32_t typedef
enum wheel_coherence_topology_code {
    /** Mutually exclusive, collectively exhaustive (MECE) partition: `sum z_i = 1`. */
    WHEEL_TOPOLOGY_MECE_PARTITION = 0,
    /** Ascending threshold strike ladder `K_1 < ... < K_n` where `z_{k+1} <= z_k`. */
    WHEEL_TOPOLOGY_ASCENDING_STRIKES = 1
};

/**
 * @brief Effective fee-adjusted bid and ask pair for a single contract.
 */
typedef struct wheel_effective_quote_t {
    double effective_bid; /**< Fee-adjusted net bid (`>= 0`). */
    double effective_ask; /**< Fee-adjusted all-in ask (`>= effective_bid`). */
} wheel_effective_quote_t;

/**
 * @brief Arbitrage, partition-coherence, and threshold-monotonicity diagnostics net of fees.
 */
typedef struct wheel_coherence_report_t {
    double sum_net_ask;                   /**< Compensated sum of fee-adjusted YES asks. */
    double sum_net_bid;                   /**< Compensated sum of fee-adjusted YES bids. */
    double long_partition_arb;            /**< `max(0, 1 - sum_net_ask)` for MECE partition. */
    double short_partition_arb;           /**< `max(0, sum_net_bid - 1)` for MECE partition. */
    double max_negrisk_synthetic_savings; /**< Max NegRisk synthetic entry cost savings. */
    double max_monotonicity_arb;          /**< `max_{i < j} (b_eff[j] - a_eff[i])^+`. */
    uint32_t optimal_negrisk_no_legs;     /**< Number of NO legs in optimal synthetic set. */
    uint32_t monotonicity_violations;     /**< Adjacent strike pairs with `b_eff[k+1] > a_eff[k]`. */
    uint32_t best_low_strike_idx;         /**< Lower strike index `i` of max monotonicity arb. */
    uint32_t best_high_strike_idx;        /**< Higher strike index `j > i` of max monotonicity arb. */
} wheel_coherence_report_t;

/**
 * @brief Configuration for uncertainty-penalized multi-outcome fractional Kelly optimization.
 */
typedef struct wheel_kelly_config_t {
    double uncertainty_aversion; /**< Epistemic penalty `gamma >= 0` in `max(0, mu - gamma*sigma)`. */
    double kelly_fraction;       /**< Fractional Kelly scaling `kappa in (0, 1]`. */
    double f_max;                /**< Maximum total bankroll fraction in `(0, 1)`. */
    double tol;                  /**< KKT projected-gradient infinity-norm tolerance (`> 0`). */
    uint32_t max_iter;           /**< Maximum BB-PGA iterations (`>= 1`). */
    uint32_t reserved;           /**< Explicit alignment padding (must be 0). */
} wheel_kelly_config_t;

/**
 * @brief Convergence and expected log-growth diagnostics from multi-outcome Kelly sizing.
 */
typedef struct wheel_kelly_report_t {
    double total_allocated_fraction;   /**< Total bankroll fraction allocated (`<= f_max`). */
    double expected_robust_log_growth; /**< Expected log-growth under penalized probabilities. */
    double expected_mean_log_growth;   /**< Expected log-growth under posterior mean probabilities. */
    uint32_t iterations;               /**< Projected Gradient Ascent iterations executed. */
    uint32_t reserved;                 /**< Explicit alignment padding. */
} wheel_kelly_report_t;

/**
 * @brief Computes fee-adjusted effective bid and ask for a single binary quote.
 *
 * @param[in]  bid       Raw bid in `[0, 1]`.
 * @param[in]  ask       Raw ask in `[0, 1]` with `ask >= bid`.
 * @param[in]  fee_rate  Fee parameter in `[0, 1)`.
 * @param[in]  fee_model Fee schedule enum (`wheel_fee_model_t`).
 * @param[out] out_quote Caller-owned output pair (non-NULL).
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_effective_bid_ask(
    double bid,
    double ask,
    double fee_rate,
    wheel_fee_model_t fee_model,
    wheel_effective_quote_t* out_quote) WHEEL_NOEXCEPT;

/**
 * @brief Strips spread/fees and removes multi-outcome overround onto the clamped simplex.
 *
 * @param[in]  bids          Array of raw bids (length `n >= 2`).
 * @param[in]  asks          Array of raw asks (length `n`, `asks[i] >= bids[i]`).
 * @param[in]  fee_rates     Array of per-outcome fee rates in `[0, 1)` (length `n`).
 * @param[in]  n             Number of mutually exclusive outcomes (`>= 2`).
 * @param[in]  fee_model     Fee schedule model.
 * @param[in]  basis         Quote reference (`Mid`, `ExecutableAsk`, or `ExecutableBid`).
 * @param[in]  method        Overround removal algorithm.
 * @param[in]  eps           Simplex floor (`0 <= eps`, `n * eps < 1`).
 * @param[out] out_implied_p Caller-owned implied probability array (length `n`).
 * @param[out] out_overround Optional pointer receiving raw overround `Q - 1` (may be NULL).
 * @param[in]  scratch       Caller-owned scratch buffer (length `>= 2 * n`).
 * @param[in]  scratch_len   Number of `double` elements in `scratch`.
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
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
    size_t scratch_len) WHEEL_NOEXCEPT;

/**
 * @brief Converts `m >= 1` descending threshold probabilities `S_k = P(X > K_k)`
 *        into `m + 1` coherent range-bucket probabilities projected onto the simplex.
 *
 * @param[in]  threshold_probs Array of `m >= 1` probabilities in `[0, 1]`.
 * @param[in]  m               Number of strikes (`>= 1`).
 * @param[in]  eps             Simplex floor (`0 <= eps`, `(m + 1) * eps < 1`).
 * @param[out] out_bucket_p    Caller-owned output array of length `m + 1`.
 * @param[in]  scratch         Caller-owned scratch buffer (length `>= m + 1`).
 * @param[in]  scratch_len     Number of `double` elements in `scratch`.
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_extract_cumulative_bracket_probabilities(
    const double* threshold_probs,
    size_t m,
    double eps,
    double* out_bucket_p,
    double* scratch,
    size_t scratch_len) WHEEL_NOEXCEPT;

/**
 * @brief Audits MECE partition or ascending-strike threshold coherence net of fees.
 *
 * @param[in]  bids       Array of raw bids (length `n >= 2`).
 * @param[in]  asks       Array of raw asks (length `n`).
 * @param[in]  fee_rates  Array of per-outcome fee rates in `[0, 1)` (length `n`).
 * @param[in]  n          Number of outcomes (`>= 2`).
 * @param[in]  fee_model  Fee schedule model.
 * @param[in]  topology   Payoff topology (`MECE` or `AscendingStrikes`).
 * @param[out] out_report Caller-owned coherence diagnostics struct (non-NULL).
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_check_coherence(
    const double* bids,
    const double* asks,
    const double* fee_rates,
    size_t n,
    wheel_fee_model_t fee_model,
    wheel_coherence_topology_t topology,
    wheel_coherence_report_t* out_report) WHEEL_NOEXCEPT;

/**
 * @brief Computes discounted break-even probability accounting for entry fee and yield drag.
 *
 * @param[in]  ask                  Raw entry ask in `[0, 1]`.
 * @param[in]  fee_rate             Fee rate in `[0, 1)`.
 * @param[in]  fee_model            Fee schedule model.
 * @param[in]  risk_free_rate       Annualized risk-free rate (finite).
 * @param[in]  venue_collateral_apy Annualized venue collateral APY (finite).
 * @param[in]  horizon_years        Time to resolution in years (`>= 0`).
 * @param[out] out_prob             Caller-owned scalar output (non-NULL).
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_discounted_break_even_probability(
    double ask,
    double fee_rate,
    wheel_fee_model_t fee_model,
    double risk_free_rate,
    double venue_collateral_apy,
    double horizon_years,
    double* out_prob) WHEEL_NOEXCEPT;

/**
 * @brief Baker & McHale (2013) analytical parameter-uncertainty shrinkage multiplier
 *        `kappa_bm = (mu - a_eff)^2 / ((mu - a_eff)^2 + sigma^2)` in `[0, 1]`.
 *
 * @param[in]  posterior_mean Forecast mean probability in `[0, 1]`.
 * @param[in]  posterior_var  Forecast epistemic variance `>= 0`.
 * @param[in]  net_ask        Fee-adjusted executable ask `> 0`.
 * @param[out] out_shrinkage  Caller-owned scalar output in `[0, 1]` (non-NULL).
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_baker_mchale_shrinkage(
    double posterior_mean,
    double posterior_var,
    double net_ask,
    double* out_shrinkage) WHEEL_NOEXCEPT;

/**
 * @brief Exact Smoczynski & Tomkins (2010) KKT water-filling multi-outcome Kelly
 *        solution when `sum(net_ask) > 1.0`.
 *
 * @param[in]  posterior_p      Posterior probabilities (length `n >= 2`).
 * @param[in]  net_ask          Fee-adjusted asks (length `n`, `sum > 1.0`).
 * @param[in]  n                Number of outcomes (`>= 2`).
 * @param[out] out_kelly        Caller-owned Kelly fractions (length `n`).
 * @param[out] out_reserve_rate Optional pointer receiving optimal reserve rate `R(S*)`.
 * @param[in]  scratch          Caller-owned scratch buffer (length `>= n`).
 * @param[in]  scratch_len      Number of `double` elements in `scratch`.
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_smoczynski_tomkins_exact_kelly(
    const double* posterior_p,
    const double* net_ask,
    size_t n,
    double* out_kelly,
    double* out_reserve_rate,
    double* scratch,
    size_t scratch_len) WHEEL_NOEXCEPT;

/**
 * @brief Optimizes uncertainty-penalized fractional multi-outcome Kelly allocations
 *        over `{ f >= 0, sum f_i <= f_max }` using zero-allocation Barzilai-Borwein PGA.
 *
 * @param[in]  bids              Raw bids (length `n >= 2`).
 * @param[in]  asks              Raw asks (length `n`).
 * @param[in]  fee_rates         Per-outcome fee rates in `[0, 1)` (length `n`).
 * @param[in]  posterior_p       Forecast posterior mean probabilities in `[0, 1]` (length `n`).
 * @param[in]  posterior_var     Forecast posterior variances `>= 0` (length `n`).
 * @param[in]  n                 Number of mutually exclusive outcomes (`>= 2`).
 * @param[in]  fee_model         Fee schedule model.
 * @param[in]  config            Kelly optimization hyperparameters (non-NULL).
 * @param[out] out_kelly         Caller-owned optimal Kelly fractions (length `n`).
 * @param[out] out_ev_per_dollar Caller-owned raw EV per dollar `mu_i / a_eff_i - 1` (length `n`).
 * @param[out] out_penalized_edge Caller-owned penalized edge `p_check_i - a_eff_i` (length `n`).
 * @param[out] out_report        Caller-owned convergence/log-growth diagnostics (non-NULL).
 * @param[in]  scratch           Caller-owned scratch buffer (length `>= 7 * n`).
 * @param[in]  scratch_len       Number of `double` elements in `scratch`.
 * @return `WHEEL_OK` on success, or a `wheel_status_t` error code.
 */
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
    size_t scratch_len) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
