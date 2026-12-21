/**
 * @file test_odds.cpp
 * @brief Unit tests for `wheel_math/odds.h` verifying microstructure fee curves,
 *        overround removal, bracket extraction, coherence/arbitrage detection,
 *        Baker-McHale shrinkage, Smoczynski-Tomkins exact Kelly, and robust BB-PGA Kelly.
 */

#include "wheel_math/odds.h"

#include <array>
#include <cmath>
#include <cstdio>
#include <cstdlib>

namespace {

void require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

void require_near(double actual, double expected, double tol, const char* msg) {
    if (!std::isfinite(actual) || std::abs(actual - expected) > tol) {
        std::fprintf(stderr, "FAIL: %s (actual=%.12g, expected=%.12g, tol=%.3g)\n",
                     msg, actual, expected, tol);
        std::exit(1);
    }
}

void test_effective_bid_ask() {
    wheel_effective_quote_t q{};
    require(wheel_math_effective_bid_ask(0.48, 0.52, 0.07, WHEEL_FEE_QUADRATIC_VARIANCE, &q) == WHEEL_OK,
            "quadratic variance ok");
    require_near(q.effective_bid, 0.48 - 0.07 * 0.48 * 0.52, 1e-12, "quad bid");
    require_near(q.effective_ask, 0.52 + 0.07 * 0.52 * 0.48, 1e-12, "quad ask");

    require(wheel_math_effective_bid_ask(0.60, 0.50, 0.02, WHEEL_FEE_FLAT_NOTIONAL, &q) == WHEEL_ERR_DOMAIN,
            "crossed book rejected");
    require(wheel_math_effective_bid_ask(0.40, 0.50, 1.0, WHEEL_FEE_GROSS_WINNINGS, &q) == WHEEL_ERR_DOMAIN,
            "fee_rate == 1 rejected");
}

void test_implied_probabilities_all_methods() {
    const std::array<double, 3> bids{0.50, 0.34, 0.20};
    const std::array<double, 3> asks{0.52, 0.36, 0.22};
    const std::array<double, 3> fees{0.0, 0.0, 0.0};
    std::array<double, 3> out_p{};
    std::array<double, 6> scratch{};
    double overround = 0.0;

    for (wheel_overround_method_t method : {WHEEL_OVERROUND_MULTIPLICATIVE,
                                            WHEEL_OVERROUND_ADDITIVE,
                                            WHEEL_OVERROUND_POWER,
                                            WHEEL_OVERROUND_SHIN}) {
        require(wheel_math_extract_implied_probabilities(
                    bids.data(), asks.data(), fees.data(), 3,
                    WHEEL_FEE_NONE, WHEEL_QUOTE_MID, method, 1e-6,
                    out_p.data(), &overround, scratch.data(), scratch.size()) == WHEEL_OK,
                "extract implied probabilities ok");
        require_near(overround, 0.07, 1e-12, "overround == 0.07");
        const double sum = out_p[0] + out_p[1] + out_p[2];
        require_near(sum, 1.0, 1e-12, "simplex sum == 1");
        require(out_p[0] > out_p[1] && out_p[1] > out_p[2], "ordering preserved");
    }
}

void test_cumulative_brackets_and_coherence() {
    const std::array<double, 3> thresholds{0.80, 0.50, 0.15};
    std::array<double, 4> buckets{};
    std::array<double, 4> scratch{};
    require(wheel_math_extract_cumulative_bracket_probabilities(
                thresholds.data(), 3, 1e-6, buckets.data(), scratch.data(), scratch.size()) == WHEEL_OK,
            "cumulative brackets ok");
    require_near(buckets[0], 0.20, 1e-12, "bucket 0");
    require_near(buckets[1], 0.30, 1e-12, "bucket 1");
    require_near(buckets[2], 0.35, 1e-12, "bucket 2");
    require_near(buckets[3], 0.15, 1e-12, "bucket 3");

    // MECE long partition arbitrage: asks sum to 0.94 < 1.0.
    const std::array<double, 2> bids_arb{0.44, 0.46};
    const std::array<double, 2> asks_arb{0.46, 0.48};
    const std::array<double, 2> fees_zero{0.0, 0.0};
    wheel_coherence_report_t report{};
    require(wheel_math_check_coherence(
                bids_arb.data(), asks_arb.data(), fees_zero.data(), 2,
                WHEEL_FEE_NONE, WHEEL_TOPOLOGY_MECE_PARTITION, &report) == WHEEL_OK,
            "coherence mece ok");
    require_near(report.long_partition_arb, 0.06, 1e-12, "long partition arb == 0.06");

    // Ascending strike monotonicity violation: strike 1 bid (0.55) > strike 0 ask (0.50).
    const std::array<double, 2> bids_mono{0.48, 0.55};
    const std::array<double, 2> asks_mono{0.50, 0.57};
    require(wheel_math_check_coherence(
                bids_mono.data(), asks_mono.data(), fees_zero.data(), 2,
                WHEEL_FEE_NONE, WHEEL_TOPOLOGY_ASCENDING_STRIKES, &report) == WHEEL_OK,
            "coherence strikes ok");
    require(report.monotonicity_violations == 1, "one monotonicity violation");
    require_near(report.max_monotonicity_arb, 0.05, 1e-12, "monotonicity arb == 0.05");
}

void test_baker_mchale_and_kelly_sizing() {
    double shrink = 0.0;
    require(wheel_math_baker_mchale_shrinkage(0.65, 0.01, 0.55, &shrink) == WHEEL_OK,
            "baker-mchale positive edge");
    require_near(shrink, 0.01 / 0.02, 1e-12, "baker-mchale exact 0.5");

    require(wheel_math_baker_mchale_shrinkage(0.50, 0.01, 0.55, &shrink) == WHEEL_OK,
            "baker-mchale negative edge");
    require_near(shrink, 0.0, 1e-12, "baker-mchale zero on negative edge");

    // Exact Smoczynski-Tomkins water-filling.
    const std::array<double, 3> post_p{0.60, 0.25, 0.15};
    const std::array<double, 3> net_ask{0.45, 0.35, 0.25};
    std::array<double, 3> exact_f{};
    std::array<double, 3> st_scratch{};
    double reserve_rate = 0.0;
    require(wheel_math_smoczynski_tomkins_exact_kelly(
                post_p.data(), net_ask.data(), 3, exact_f.data(), &reserve_rate,
                st_scratch.data(), st_scratch.size()) == WHEEL_OK,
            "smoczynski-tomkins ok");
    require(exact_f[0] > 0.0 && exact_f[1] == 0.0 && exact_f[2] == 0.0, "only positive-edge leg funded");

    // Multi-outcome robust fractional Kelly.
    const std::array<double, 3> bids{0.43, 0.33, 0.23};
    const std::array<double, 3> asks{0.45, 0.35, 0.25};
    const std::array<double, 3> fees{0.0, 0.0, 0.0};
    const std::array<double, 3> post_var{0.0025, 0.0025, 0.0025};
    const wheel_kelly_config_t cfg{
        .uncertainty_aversion = 0.5,
        .kelly_fraction = 0.5,
        .f_max = 0.25,
        .tol = 1e-11,
        .max_iter = 300,
        .reserved = 0,
    };
    std::array<double, 3> out_kelly{};
    std::array<double, 3> out_ev{};
    std::array<double, 3> out_edge{};
    std::array<double, 21> kelly_scratch{};
    wheel_kelly_report_t report{};

    require(wheel_math_optimize_multi_outcome_kelly(
                bids.data(), asks.data(), fees.data(), post_p.data(), post_var.data(), 3,
                WHEEL_FEE_NONE, &cfg, out_kelly.data(), out_ev.data(), out_edge.data(),
                &report, kelly_scratch.data(), kelly_scratch.size()) == WHEEL_OK,
            "multi-outcome kelly ok");
    require(out_kelly[0] > 0.0 && out_kelly[0] <= cfg.f_max + 1e-12, "outcome 0 allocated within f_max");
    require(report.total_allocated_fraction <= cfg.f_max + 1e-12, "total <= f_max");
    require(report.expected_robust_log_growth > 0.0, "positive robust log growth");
    require_near(out_ev[0], 0.60 / 0.45 - 1.0, 1e-12, "ev per dollar outcome 0");
}

} // namespace

int main() {
    test_effective_bid_ask();
    test_implied_probabilities_all_methods();
    test_cumulative_brackets_and_coherence();
    test_baker_mchale_and_kelly_sizing();
    std::printf("All wheel_math odds tests passed.\n");
    return 0;
}
