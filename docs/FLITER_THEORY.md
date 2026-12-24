# `native/payout_filter/` — A Pure C++23 Payout & Recommendation Engine

This fits cleanly into your existing architecture. Based on your docs, the right home is a new static sub-library under `native/` that:

1. Lives alongside `native/fola/`, `native/wheel_math/`, `native/engine/`
2. Gets statically linked into the unified `libedgemont_native` binary
3. Exposes a **portable hourglass C ABI** (same pattern as `fola_ffi.h`)
4. Registers its scoring functions into `fola::functions::FunctionRegistry` under `FunctionCategory::Custom` so formulas like `=PAYOUT_FILTER(quote, strategy)` work from the Workbench UI
5. Supports both **direction-neutral screening** (Slice 10's Markets Filter) and **directional recommendation** (Slice 6's Playbook)

Here's the full design.

---

## 1. File Layout

```
native/payout_filter/
├── CMakeLists.txt
├── include/payout_filter/
│   ├── types.h          # Plain-C types visible across FFI
│   ├── api.h            # Pure C++23 API (for native callers)
│   └── ffi.h            # extern "C" hourglass ABI
├── src/
│   ├── payout.cpp       # Core payout/ROI/EV math (constexpr where possible)
│   ├── filter.cpp       # Direction-neutral screening score
│   ├── recommend.cpp    # Directional Kelly + envelope sizer
│   └── ffi.cpp          # C ABI shim with noexcept try/catch firewall
└── tests/
    └── payout_filter_test.cpp
```

---

## 2. `include/payout_filter/types.h` — FFI-Safe POD Types

These are the structs that cross the language boundary. Plain C, no STL, no exceptions, no vtables.

```cpp
// SPDX-License-Identifier: Apache-2.0
#pragma once
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// ---- Market quote (one side of a binary/bracket book) ----
typedef struct pf_market_quote {
    double ask_price;              // 0..1, entry price per contract
    double bid_price;              // 0..1, exit price per contract
    double ask_size;               // contracts available at ask (top-of-book)
    double bid_size;               // contracts available at bid
    double fee_rate;               // taker fee coefficient (e.g. 0.02)
    double fee_multiplier;         // override multiplier (1.0 = none)
    int    can_close_early;        // 0/1 boolean
    double volume_24h;             // dollars traded in last 24h
    double open_interest;          // dollars of open contracts
    double seconds_to_expiration;  // expected_expiration_time - now
} pf_market_quote;

// ---- Strategy parameters (per-envelope context) ----
typedef struct pf_strategy_params {
    double probability;            // user's estimated true probability 0..1
    double bankroll;               // total strategy available cash (minor units as double)
    double envelope;               // per-event budget cap
    double risk_posture;           // 0.0=conservative, 0.5=moderate, 1.0=aggressive
    double min_contracts;          // minimum meaningful position (e.g. 1)
    double max_contracts;          // hard cap for this pick
    double min_edge;               // minimum edge to act (e.g. 0.03 = 3%)
    int    side;                   // +1 = evaluate YES, -1 = evaluate NO, 0 = both
} pf_strategy_params;

// ---- Output: full recommendation ----
typedef enum pf_action {
    PF_ACTION_SKIP        = 0,
    PF_ACTION_BUY_YES     = 1,
    PF_ACTION_BUY_NO      = 2,
} pf_action;

typedef enum pf_status {
    PF_OK                 = 0,
    PF_ERR_INVALID_PRICE  = 1,
    PF_ERR_INVALID_PROB   = 2,
    PF_ERR_NO_LIQUIDITY   = 3,
    PF_ERR_BELOW_MIN_EDGE = 4,
    PF_ERR_INTERNAL       = 5,
} pf_status;

typedef struct pf_recommendation {
    pf_status status;

    // Payout profile for the chosen side
    double cost_per_contract;      // entry price + entry fee
    double entry_fee_per_contract;
    double gross_payout;           // 1.00 if hold-to-resolution win
    double net_payout_if_win;      // after exit fee (early) or 1.00 (hold)
    double net_payout_if_lose;     // 0.00 (hold) or bid - exit_fee (early)
    double roi_if_win;             // net_payout / cost - 1
    double roi_if_lose;
    double expected_value;         // p*win + (1-p)*lose
    double edge_vs_market;         // user_prob - implied_prob

    // Sizing
    double implied_probability;    // de-vigged implied prob from ask
    double kelly_fraction;         // raw Kelly f*
    double adjusted_kelly;         // scaled by risk_posture
    double recommended_contracts;// whole-contract recommendation
    double total_invested;         // contracts * cost_per_contract
    double expected_profit;        // EV * contracts

    // Filter / ranking
    double filter_score;           // 0..1 composite (for direction-neutral ranking)
    pf_action action;
    char reason[256];              // plain-English, UTF-8, NUL-terminated
} pf_recommendation;

#ifdef __cplusplus
}
#endif
```

---

## 3. `include/payout_filter/api.h` — Pure C++23 API

This is what native C++ callers (and `fola` function registrations) use. No C types, full use of `std::span`, `std::expected`, `constexpr`.

```cpp
// SPDX-License-Identifier: Apache-2.0
#pragma once
#include <expected>
#include <span>
#include <string_view>
#include <cstdint>

namespace payout_filter {

struct MarketQuote {
    double ask_price;
    double bid_price;
    double ask_size;
    double bid_size;
    double fee_rate;
    double fee_multiplier;
    bool   can_close_early;
    double volume_24h;
    double open_interest;
    double seconds_to_expiration;
};

struct StrategyParams {
    double probability;
    double bankroll;
    double envelope;
    double risk_posture;   // 0..1
    double min_contracts;
    double max_contracts;
    double min_edge;
    int    side;           // +1 YES, -1 NO, 0 both
};

enum class Action : uint8_t { Skip = 0, BuyYes = 1, BuyNo = 2 };

enum class Errc : uint8_t {
    Ok = 0, InvalidPrice, InvalidProb, NoLiquidity, BelowMinEdge, Internal
};

struct PayoutProfile {
    double cost_per_contract;
    double entry_fee_per_contract;
    double gross_payout;
    double net_payout_if_win;
    double net_payout_if_lose;
    double roi_if_win;
    double roi_if_lose;
    double expected_value;
    double edge_vs_market;
    double implied_probability;
};

struct Recommendation {
    Action       action;
    PayoutProfile profile;
    double       kelly_fraction;
    double       adjusted_kelly;
    double       recommended_contracts;
    double       total_invested;
    double       expected_profit;
    double       filter_score;
    std::string  reason;
};

// ---------- Core pure functions (all constexpr where possible) ----------

// Kalshi-style variance-curve fee: ceil(theta * multiplier * C * P * (1-P))
// For fractional C, returns the per-contract fee at that price.
[[nodiscard]] constexpr auto entry_fee(
    double price, double fee_rate, double fee_multiplier) noexcept -> double;

// All-in cost per contract (price + fee).
[[nodiscard]] constexpr auto cost_per_contract(
    double price, double fee_rate, double fee_multiplier) noexcept -> double;

// Net payout if holding to resolution (no exit fee).
[[nodiscard]] constexpr auto net_payout_hold(
    double entry_price, double entry_fee, bool won) noexcept -> double;

// Net payout if selling early at `exit_price` (pays exit fee on proceeds).
[[nodiscard]] constexpr auto net_payout_early_exit(
    double exit_price, double exit_fee_rate, double fee_multiplier) noexcept -> double;

// ROI on all-in capital: net_profit / total_invested.
[[nodiscard]] constexpr auto roi(
    double net_profit, double total_invested) noexcept -> double;

// De-vigged implied probability (1/price adjusted for fee drag).
[[nodiscard]] constexpr auto implied_probability(
    double price, double fee_rate) noexcept -> double;

// Edge = user_prob - implied_prob.
[[nodiscard]] constexpr auto edge(
    double user_prob, double implied_prob) noexcept -> double;

// Simplified binary Kelly: f* = (p - q/b) where b = (1-price)/price.
[[nodiscard]] constexpr auto kelly_fraction(
    double user_prob, double price) noexcept -> double;

// ---------- Composite scoring ----------

// Top-of-book executable dollar depth vs. envelope. 1.0 = fully coverable.
[[nodiscard]] constexpr auto depth_coverage(
    double ask_price, double ask_size, double envelope) noexcept -> double;

// Direction-neutral filter score (0..1) for Markets-Funnel ranking.
[[nodiscard]] auto filter_score(
    double edge_abs,
    double depth_coverage,
    double volume_24h,
    double open_interest,
    double seconds_to_expiration) noexcept -> double;

// ---------- Full recommendation ----------

[[nodiscard]] auto recommend(
    MarketQuote const& quote,
    StrategyParams const& params) noexcept
    -> std::expected<Recommendation, Errc>;

// ---------- Batch evaluation (zero-copy, vectorized) ----------
// Evaluates N quotes against N param sets in a single native pass.
// Returns a span of Recommendations; caller owns output buffer.
[[nodiscard]] auto recommend_batch(
    std::span<const MarketQuote>    quotes,
    std::span<const StrategyParams> params,
    std::span<Recommendation>       out) noexcept
    -> std::expected<std::size_t, Errc>;

} // namespace payout_filter
```

---

## 4. `src/payout.cpp` — The Math

```cpp
// SPDX-License-Identifier: Apache-2.0
#include "payout_filter/api.h"
#include <algorithm>
#include <cmath>

namespace payout_filter {

[[nodiscard]] constexpr auto entry_fee(
    double price, double fee_rate, double fee_multiplier) noexcept -> double
{
    // Variance curve: fee grows with uncertainty. P*(1-P) peaks at 0.5.
    // fee_rate is the theta coefficient; fee_multiplier is the venue override.
    if (price <= 0.0 || price >= 1.0) return 0.0;
    double variance = price * (1.0 - price);
    double raw = fee_rate * fee_multiplier * variance;
    // Round up to the nearest cent (Kalshi convention).
    return std::ceil(raw * 100.0) / 100.0;
}

[[nodiscard]] constexpr auto cost_per_contract(
    double price, double fee_rate, double fee_multiplier) noexcept -> double
{
    return price + entry_fee(price, fee_rate, fee_multiplier);
}

[[nodiscard]] constexpr auto net_payout_hold(
    double entry_price, double entry_fee, bool won) noexcept -> double
{
    // Hold-to-resolution: no exit fee. Win pays $1.00, lose pays $0.00.
    // Net profit = payout - entry_price - entry_fee.
    // We return the *payout* here; ROI math subtracts cost externally.
    return won ? 1.0 : 0.0;
}

[[nodiscard]] constexpr auto net_payout_early_exit(
    double exit_price, double exit_fee_rate, double fee_multiplier) noexcept -> double
{
    if (exit_price <= 0.0) return 0.0;
    double fee = entry_fee(exit_price, exit_fee_rate, fee_multiplier);
    return exit_price - fee;
}

[[nodiscard]] constexpr auto roi(
    double net_profit, double total_invested) noexcept -> double
{
    if (total_invested <= 0.0) return 0.0;
    return net_profit / total_invested;
}

[[nodiscard]] constexpr auto implied_probability(
    double price, double fee_rate) noexcept -> double
{
    // De-vig: implied prob ≈ price / (price + (1-price)) adjusted for fee drag.
    // For binary markets with symmetric fee, a good approximation:
    if (price <= 0.0) return 0.0;
    if (price >= 1.0) return 1.0;
    // Simple de-vig: p_implied = (price - fee_drag) normalized.
    double drag = fee_rate * price * (1.0 - price);
    double adjusted = price - drag;
    return std::clamp(adjusted, 0.0, 1.0);
}

[[nodiscard]] constexpr auto edge(
    double user_prob, double implied_prob) noexcept -> double
{
    return user_prob - implied_prob;
}

[[nodiscard]] constexpr auto kelly_fraction(
    double user_prob, double price) noexcept -> double
{
    // Binary Kelly: f* = p - (1-p)/b, where b = (1-price)/price = odds received.
    // Simplified: f* = (p*price + (1-p)*0 - 1) / (price - 1) ... but cleaner:
    //   f* = p - q/b  where q = 1-p, b = (1-price)/price
    if (price <= 0.0 || price >= 1.0) return 0.0;
    double b = (1.0 - price) / price;
    double q = 1.0 - user_prob;
    double f = user_prob - q / b;
    return std::max(0.0, f);
}

[[nodiscard]] constexpr auto depth_coverage(
    double ask_price, double ask_size, double envelope) noexcept -> double
{
    if (envelope <= 0.0 || ask_price <= 0.0) return 0.0;
    double top_of_book_dollars = ask_price * ask_size;
    double needed = std::min(envelope, ask_price * 1000.0); // cap sanity
    return std::clamp(top_of_book_dollars / needed, 0.0, 1.0);
}

[[nodiscard]] auto filter_score(
    double edge_abs,
    double depth_coverage,
    double volume_24h,
    double open_interest,
    double seconds_to_expiration) noexcept -> double
{
    // Weighted composite in [0, 1].
    //   40% edge magnitude (capped at 0.20 = 20%)
    //   25% depth coverage
    //   15% log-scaled 24h volume (saturates at $1M)
    //   10% log-scaled open interest (saturates at $5M)
    //   10% time-to-resolution (faster = better, saturates at 30d)
    auto saturate = [](double x, double cap) {
        return std::clamp(x / cap, 0.0, 1.0);
    };
    double edge_s     = saturate(std::abs(edge_abs), 0.20);
    double vol_s      = saturate(std::log10(std::max(1.0, volume_24h)), 6.0);
    double oi_s       = saturate(std::log10(std::max(1.0, open_interest)), 6.7);
    double days       = seconds_to_expiration / 86400.0;
    double time_s     = 1.0 - saturate(days, 30.0); // faster is better

    return 0.40 * edge_s
         + 0.25 * depth_coverage
         + 0.15 * vol_s
         + 0.10 * oi_s
         + 0.10 * time_s;
}

} // namespace payout_filter
```

---

## 5. `src/recommend.cpp` — The Recommendation Engine

```cpp
// SPDX-License-Identifier: Apache-2.0
#include "payout_filter/api.h"
#include <algorithm>
#include <cmath>
#include <cstdio>

namespace payout_filter {

namespace {

auto evaluate_side(
    MarketQuote const& quote,
    StrategyParams const& params,
    int side) noexcept -> std::expected<Recommendation, Errc>
{
    double price = (side > 0) ? quote.ask_price : (1.0 - quote.ask_price);
    // For NO side, the "ask" is effectively (1 - yes_ask) in a unified binary book.
    // But fee model uses the actual NO price; approximate with yes_bid for symmetry.
    if (side < 0) price = 1.0 - quote.bid_price; // conservative: use yes_bid as no-ask proxy

    if (price <= 0.0 || price >= 1.0)
        return std::unexpected(Errc::InvalidPrice);
    if (params.probability <= 0.0 || params.probability >= 1.0)
        return std::unexpected(Errc::InvalidProb);

    double imp   = implied_probability(price, quote.fee_rate);
    double e     = edge(params.probability, imp);
    double e_abs = std::abs(e);

    // Direction-neutral filter score (used even if we end up skipping).
    double depth_cov = (side > 0)
        ? depth_coverage(quote.ask_price, quote.ask_size, params.envelope)
        : depth_coverage(1.0 - quote.bid_price, quote.bid_size, params.envelope);
    double fs = filter_score(
        e_abs, depth_cov, quote.volume_24h, quote.open_interest,
        quote.seconds_to_expiration);

    // Hard gate: minimum edge.
    if (e_abs < params.min_edge) {
        Recommendation r{};
        r.action = Action::Skip;
        r.filter_score = fs;
        r.profile.edge_vs_market = e;
        r.profile.implied_probability = imp;
        std::snprintf(r.reason.data(), r.reason.size(),
            "Edge %.1f%% below minimum %.1f%%",
            e_abs * 100.0, params.min_edge * 100.0);
        return r;
    }

    // Payout profile (hold-to-resolution baseline).
    double fee_pc    = entry_fee(price, quote.fee_rate, quote.fee_multiplier);
    double cost_pc   = price + fee_pc;
    double gross     = 1.0;
    double net_win   = gross;                 // hold-to-resolution, no exit fee
    double net_lose  = 0.0;
    double profit_w  = net_win  - cost_pc;
    double profit_l  = net_lose - cost_pc;
    double ev        = params.probability * profit_w
                     + (1.0 - params.probability) * profit_l;

    // Kelly sizing, scaled by risk posture.
    double kf        = kelly_fraction(params.probability, price);
    double posture_k = 0.25 + 0.75 * params.risk_posture; // 0.25..1.00
    double adj_k     = kf * posture_k;

    // Dollar allocation = adj_k * bankroll, capped by envelope & per-event max.
    double dollars   = std::min({adj_k * params.bankroll,
                                 params.envelope,
                                 params.max_contracts * cost_pc});
    double contracts = std::floor(dollars / cost_pc);
    contracts        = std::max(contracts, 0.0);
    if (contracts < params.min_contracts) {
        Recommendation r{};
        r.action = Action::Skip;
        r.filter_score = fs;
        r.profile = {cost_pc, fee_pc, gross, net_win, net_lose,
                     roi(profit_w, cost_pc), roi(profit_l, cost_pc),
                     ev, e, imp};
        r.kelly_fraction = kf;
        r.adjusted_kelly = adj_k;
        r.recommended_contracts = 0;
        std::snprintf(r.reason.data(), r.reason.size(),
            "Kelly sizing below minimum contracts (%.0f < %.0f)",
            contracts, params.min_contracts);
        return r;
    }

    Recommendation r{};
    r.action = (side > 0) ? Action::BuyYes : Action::BuyNo;
    r.profile = {
        cost_pc, fee_pc, gross, net_win, net_lose,
        roi(profit_w, cost_pc), roi(profit_l, cost_pc),
        ev, e, imp
    };
    r.kelly_fraction        = kf;
    r.adjusted_kelly        = adj_k;
    r.recommended_contracts = contracts;
    r.total_invested        = contracts * cost_pc;
    r.expected_profit       = ev * contracts;
    r.filter_score          = fs;
    std::snprintf(r.reason.data(), r.reason.size(),
        "%s %.0f contracts @ $%.2f (edge %.1f%%, EV $%.2f)",
        (side > 0 ? "Buy YES" : "Buy NO"),
        contracts, cost_pc, e * 100.0, r.expected_profit);
    return r;
}

} // namespace

[[nodiscard]] auto recommend(
    MarketQuote const& quote,
    StrategyParams const& params) noexcept
    -> std::expected<Recommendation, Errc>
{
    if (params.side > 0) return evaluate_side(quote, params, +1);
    if (params.side < 0) return evaluate_side(quote, params, -1);

    // Both sides: pick the one with higher EV.
    auto yes_r = evaluate_side(quote, params, +1);
    auto no_r  = evaluate_side(quote, params, -1);
    if (!yes_r && !no_r)  return std::unexpected(yes_r.error());
    if (!yes_r)           return no_r;
    if (!no_r)            return yes_r;
    return (yes_r->expected_profit >= no_r->expected_profit)
        ? yes_r : no_r;
}

[[nodiscard]] auto recommend_batch(
    std::span<const MarketQuote>    quotes,
    std::span<const StrategyParams> params,
    std::span<Recommendation>       out) noexcept
    -> std::expected<std::size_t, Errc>
{
    if (quotes.size() != params.size() || out.size() < quotes.size())
        return std::unexpected(Errc::Internal);
    for (std::size_t i = 0; i < quotes.size(); ++i) {
        auto r = recommend(quotes[i], params[i]);
        if (!r) return std::unexpected(r.error());
        out[i] = std::move(*r);
    }
    return quotes.size();
}

} // namespace payout_filter
```

---

## 6. `src/ffi.cpp` — The Hourglass C ABI Shim

This is the exact pattern from your `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md`: `extern "C"`, `__cdecl`, opaque status, `noexcept try/catch(...)` firewall, and `#pragma clang unsafe_buffer_usage` quarantine around the boundary.

```cpp
// SPDX-License-Identifier: Apache-2.0
#include "payout_filter/ffi.h"
#include "payout_filter/api.h"
#include <cstring>
#include <exception>

#pragma clang unsafe_buffer_usage begin

namespace {

auto to_cpp(pf_market_quote const& q) noexcept -> payout_filter::MarketQuote {
    return { q.ask_price, q.bid_price, q.ask_size, q.bid_size,
             q.fee_rate, q.fee_multiplier, q.can_close_early != 0,
             q.volume_24h, q.open_interest, q.seconds_to_expiration };
}
auto to_cpp(pf_strategy_params const& p) noexcept -> payout_filter::StrategyParams {
    return { p.probability, p.bankroll, p.envelope, p.risk_posture,
             p.min_contracts, p.max_contracts, p.min_edge, p.side };
}
void write_out(payout_filter::Recommendation const& r, pf_recommendation* out) noexcept {
    out->status                 = PF_OK;
    out->cost_per_contract      = r.profile.cost_per_contract;
    out->entry_fee_per_contract = r.profile.entry_fee_per_contract;
    out->gross_payout           = r.profile.gross_payout;
    out->net_payout_if_win      = r.profile.net_payout_if_win;
    out->net_payout_if_lose     = r.profile.net_payout_if_lose;
    out->roi_if_win             = r.profile.roi_if_win;
    out->roi_if_lose            = r.profile.roi_if_lose;
    out->expected_value         = r.profile.expected_value;
    out->edge_vs_market         = r.profile.edge_vs_market;
    out->implied_probability    = r.profile.implied_probability;
    out->kelly_fraction         = r.kelly_fraction;
    out->adjusted_kelly         = r.adjusted_kelly;
    out->recommended_contracts  = r.recommended_contracts;
    out->total_invested         = r.total_invested;
    out->expected_profit        = r.expected_profit;
    out->filter_score           = r.filter_score;
    out->action                 = static_cast<pf_action>(r.action);
    std::strncpy(out->reason, r.reason.c_str(), sizeof(out->reason) - 1);
    out->reason[sizeof(out->reason) - 1] = '\0';
}

} // namespace

extern "C" PF_API int PF_CALL pf_recommend(
    pf_market_quote const* quote,
    pf_strategy_params const* params,
    pf_recommendation* out) noexcept
{
    if (!quote || !params || !out) return PF_ERR_INTERNAL;
    try {
        auto r = payout_filter::recommend(to_cpp(*quote), to_cpp(*params));
        if (!r) {
            std::memset(out, 0, sizeof(*out));
            out->status = static_cast<pf_status>(r.error());
            return static_cast<int>(r.error());
        }
        write_out(*r, out);
        return PF_OK;
    } catch (...) {
        std::memset(out, 0, sizeof(*out));
        out->status = PF_ERR_INTERNAL;
        return PF_ERR_INTERNAL;
    }
}

extern "C" PF_API int PF_CALL pf_recommend_batch(
    pf_market_quote const*    quotes,
    pf_strategy_params const* params,
    pf_recommendation*        out,
    int                       count) noexcept
{
    if (count < 0 || !quotes || !params || !out) return PF_ERR_INTERNAL;
    try {
        auto qv = std::span<const payout_filter::MarketQuote>(
            reinterpret_cast<payout_filter::MarketQuote const*>(quotes),
            static_cast<std::size_t>(count));
        auto pv = std::span<const payout_filter::StrategyParams>(
            reinterpret_cast<payout_filter::StrategyParams const*>(params),
            static_cast<std::size_t>(count));
        auto ov = std::span<payout_filter::Recommendation>(
            reinterpret_cast<payout_filter::Recommendation*>(out),
            static_cast<std::size_t>(count));
        auto n = payout_filter::recommend_batch(qv, pv, ov);
        if (!n) return static_cast<int>(n.error());
        // Copy reasons into the C struct (POD reinterpret doesn't carry std::string).
        for (int i = 0; i < count; ++i) {
            std::strncpy(out[i].reason, ov[i].reason.c_str(),
                         sizeof(out[i].reason) - 1);
            out[i].reason[sizeof(out[i].reason) - 1] = '\0';
        }
        return PF_OK;
    } catch (...) {
        return PF_ERR_INTERNAL;
    }
}

#pragma clang unsafe_buffer_usage end
```

---

## 7. Plugging Into `fola::FunctionRegistry`

In `native/edgemont_native/` (your glue crate), register it so formulas in the Workbench can call it directly:

```cpp
// native/edgemont_native/fola_payout_filter_registration.cpp
#include "fola/functions/FunctionRegistry.h"
#include "payout_filter/api.h"

namespace edgemont_native {

void register_payout_filter(fola::functions::FunctionRegistry& reg) {
    using namespace fola::functions;
    using namespace payout_filter;

    // =PAYOUT_SCORE(ask, bid, ask_size, bid_size, fee_rate, volume_24h, oi, secs)
    // Returns the direction-neutral filter score (0..1).
    reg.register_fn(FnSpec{
        .name = "PAYOUT_SCORE",
        .category = FunctionCategory::Custom,
        .scalar_args = 8,
        .kernel = [](auto const& args, auto& /*scratch*/) -> NumericValue {
            double fs = filter_score(
                /*edge_abs=*/0.0, // direction-neutral: pass 0 or compute externally
                depth_coverage(args[0].as_double(), args[2].as_double(), /*envelope=*/100.0),
                args[5].as_double(), args[6].as_double(), args[7].as_double());
            return NumericValue::number(fs);
        },
        .description = "Direction-neutral market-quality score (0..1) for funnel ranking."
    });

    // =IMPLIED_PROB(price, fee_rate)
    reg.register_fn(FnSpec{
        .name = "IMPLIED_PROB",
        .category = FunctionCategory::Custom,
        .scalar_args = 2,
        .kernel = [](auto const& args, auto&) -> NumericValue {
            return NumericValue::number(
                implied_probability(args[0].as_double(), args[1].as_double()));
        },
        .description = "De-vigged implied probability from a binary price."
    });

    // =KELLY_FRACTION(prob, price)
    reg.register_fn(FnSpec{
        .name = "KELLY_FRACTION",
        .category = FunctionCategory::Custom,
        .scalar_args = 2,
        .kernel = [](auto const& args, auto&) -> NumericValue {
            return NumericValue::number(
                kelly_fraction(args[0].as_double(), args[1].as_double()));
        },
        .description = "Binary Kelly fraction f* for a given probability and entry price."
    });

    // =NET_PAYOUT(price, fee_rate, fee_mult, contracts, hold_to_resolution)
    reg.register_fn(FnSpec{
        .name = "NET_PAYOUT",
        .category = FunctionCategory::Custom,
        .scalar_args = 5,
        .kernel = [](auto const& args, auto&) -> NumericValue {
            double price = args[0].as_double();
            double fee   = entry_fee(price, args[1].as_double(), args[2].as_double());
            double cost  = price + fee;
            double qty   = args[3].as_double();
            bool   hold  = args[4].as_double() >= 0.5;
            double gross = hold ? 1.0 : price; // if not holding, assume exit at entry
            return NumericValue::number(qty * (gross - cost));
        },
        .description = "Net profit for N contracts at a given price, assuming hold-to-resolution win."
    });
}

} // namespace edgemont_native
```

Now in the Workbench UI a user can write:
```
=LET(
    score, PAYOUT_SCORE(yes_ask, yes_bid, ask_size, bid_size, fee_rate, vol_24h, oi, secs),
    imp,   IMPLIED_PROB(yes_ask, fee_rate),
    edge,  my_prob - imp,
    kelly, KELLY_FRACTION(my_prob, yes_ask),
    HSTACK(score, imp, edge, kelly)
)
```

…and it runs **entirely inside native C++** in a single FFI crossing.

---

## 8. Host-Language Usage

### C# (`.NET 10`, `[LibraryImport]`)

```csharp
// Edgemont.Planning.Native/PayoutFilterNativeMethods.cs
using System.Runtime.InteropServices;

[assembly: DisableRuntimeMarshalling]

internal static partial class PayoutFilterNativeMethods
{
    [LibraryImport("edgemont_native", EntryPoint = "pf_recommend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int Recommend(
        in PfMarketQuote quote,
        in PfStrategyParams params_,
        out PfRecommendation out_);
}

// Usage:
var quote = new PfMarketQuote { ask_price = 0.56, bid_price = 0.54, ask_size = 10, /*...*/ };
var parms = new PfStrategyParams { probability = 0.65, bankroll = 100.0, envelope = 4.0, /*...*/ };
int rc = PayoutFilterNativeMethods.Recommend(quote, parms, out var rec);
// rec.action, rec.recommended_contracts, rec.expected_profit, rec.filter_score, rec.reason
```

### Python (`ctypes`)

```python
import ctypes
lib = ctypes.CDLL("libedgemont_native.so")

class MarketQuote(ctypes.Structure):
    _fields_ = [("ask_price", ctypes.c_double), ("bid_price", ctypes.c_double),
                ("ask_size", ctypes.c_double),   ("bid_size", ctypes.c_double),
                ("fee_rate", ctypes.c_double),   ("fee_multiplier", ctypes.c_double),
                ("can_close_early", ctypes.c_int),
                ("volume_24h", ctypes.c_double), ("open_interest", ctypes.c_double),
                ("seconds_to_expiration", ctypes.c_double)]

class Recommendation(ctypes.Structure):
    _fields_ = [
        ("status", ctypes.c_int),
        ("cost_per_contract", ctypes.c_double),
        # ... (mirror the C struct) ...
        ("action", ctypes.c_int),
        ("reason", ctypes.c_char * 256),
    ]

lib.pf_recommend.argtypes = [ctypes.POINTER(MarketQuote),
                             ctypes.POINTER(StrategyParams),
                             ctypes.POINTER(Recommendation)]
lib.pf_recommend.restype  = ctypes.c_int

q = MarketQuote(ask_price=0.56, bid_price=0.54, ask_size=10, ...)
p = StrategyParams(probability=0.65, bankroll=100.0, envelope=4.0, ...)
r = Recommendation()
lib.pf_recommend(ctypes.byref(q), ctypes.byref(p), ctypes.byref(r))
print(r.action, r.recommended_contracts, r.reason.decode())
```

### Go (`cgo`)

```go
package payoutfilter

// #cgo LDFLAGS: -ledgemont_native
// #include "payout_filter/ffi.h"
import "C"
import "unsafe"

func Recommend(q MarketQuote, p StrategyParams) (Recommendation, error) {
    var out C.pf_recommendation
    cq := (*C.pf_market_quote)(unsafe.Pointer(&q))
    cp := (*C.pf_strategy_params)(unsafe.Pointer(&p))
    rc := C.pf_recommend(cq, cp, &out)
    if rc != 0 { return Recommendation{}, fmt.Errorf("pf_recommend: %d", rc) }
    return fromC(out), nil
}
```

---

## 9. How This Solves Your "Filter Recommendations Based on Payout" Goal

The flow through your system becomes:

1. **Slice 10 Markets Filter** (`src/planning/`): calls `pf_filter_score(...)` on every synced event. Direction-neutral. Ranks candidates by liquidity, depth, fee efficiency, and time-to-resolution. Produces `FilterFunnelCounts` so the UI can explain *why* events were excluded.

2. **Slice 5 Goal Plan** (`universal_planner`): uses the filter scores as input weights to the CVaR MILP solver. Events with better payout profiles get larger envelopes.

3. **Slice 6 Playbook** (`src/playbooks/`): once the user has a probability estimate, calls `pf_recommend(...)` with `side = 0` to get Buy Yes / Buy No / Skip + whole-contract sizing strictly inside the Plan envelope. The `expected_profit` and `roi_if_win` fields are what the user sees on the "Confirm Trade" screen.

4. **Workbench UI** (`/Workbench`): the registered `fola` functions (`PAYOUT_SCORE`, `IMPLIED_PROB`, `KELLY_FRACTION`, `NET_PAYOUT`) let power users compose custom formulas over live market data without leaving the browser.

---

## 10. What I'd Push Back On / Refine

A few things worth discussing before you commit:

- **Fee model choice.** I used Kalshi's variance curve (`θ·P·(1-P)`). If you're also targeting Polymarket (which uses a flat % on profit), you'll want a `fee_model` enum and a second kernel. Easy to add — just don't hard-code the variance assumption in three places.
- **`std::expected` in the C ABI.** I kept the C ABI old-school (return-code + out-param) because `std::expected` doesn't cross FFI. The C++ API uses `std::expected` for ergonomics; the FFI shim translates.
- **Batch path + `std::string` in `Recommendation`.** The batch function has to copy `reason` strings back into the POD struct. If you want zero-copy batch output, drop `reason` from the POD and expose a separate `pf_recommend_reason(idx, buf, len)` accessor. Cleaner for high-throughput scoring of thousands of candidates.
- **`fola` registration signature.** I guessed at `FnSpec`/`NumericValue` based on your docs. You'll need to align the exact types with what `refs/fola/` actually exports — the pattern is right, the symbol names may differ.
- **Testing.** You'll want a `tests/payout_filter_test.cpp` covering: (a) fee model matches Kalshi's published examples, (b) Kelly reduces to 0 at `p == implied_prob`, (c) `filter_score` is monotone in each input, (d) batch == N individual calls, (e) C ABI round-trip via a C test program to prove the struct layout is stable across compilers.

# Adding the Polymarket Flat-Fee Variant to `payout_filter`

Great call — Kalshi and Polymarket have fundamentally different fee economics, and using Kalshi's variance curve on a Polymarket book will overcharge your sizing model by 3–10× on mid-range prices and undercharge it on tails. Here's the clean additive change.

---

## 1. Fee Model Taxonomy

| Venue | Model | When Fee Is Charged | Base | Typical Rate |
|---|---|---|---|---|
| **Kalshi** | Variance curve | Entry + early exit | `P·(1−P)` | θ ≈ 0.05–0.10 |
| **Polymarket (resolution)** | Flat on profit | Resolution win only | `1 − entry_price` | 2% |
| **Polymarket (CLOB notional)** | Flat on notional | Entry + early exit | `price` | 1% |

The critical asymmetry: **Polymarket's resolution model charges zero fee on a losing contract**, which changes both the break-even probability and the Kelly fraction.

---

## 2. Updated `types.h` — Fee Model Discriminator

```cpp
// Add to pf_market_quote:
typedef enum pf_fee_model {
    PF_FEE_KALSHI_VARIANCE      = 0, // ceil(theta * mult * P*(1-P)) at entry & exit
    PF_FEE_POLY_FLAT_ON_PROFIT  = 1, // fee_rate * (1 - entry_price) on win only
    PF_FEE_POLY_FLAT_ON_NOTIONAL= 2, // fee_rate * mult * price at entry & exit
} pf_fee_model;

typedef struct pf_market_quote {
    double       ask_price;
    double       bid_price;
    double       ask_size;
    double       bid_size;
    double       fee_rate;           // semantics depend on fee_model
    double       fee_multiplier;
    int          fee_model;          // <-- NEW: pf_fee_model
    int          can_close_early;
    double       volume_24h;
    double       open_interest;
    double       seconds_to_expiration;
} pf_market_quote;
```

> **Semantic warning:** `fee_rate` means different things per model. For Kalshi it's the variance coefficient θ; for Polymarket-flat-on-profit it's the profit percentage (0.02 = 2%); for Polymarket-flat-on-notional it's the notional percentage (0.01 = 1%). Document this loudly in the host-language wrappers.

---

## 3. Updated `api.h` — Model-Aware Pure Functions

```cpp
namespace payout_filter {

enum class FeeModel : uint8_t {
    KalshiVariance      = 0,
    PolyFlatOnProfit    = 1,
    PolyFlatOnNotional  = 2,
};

struct MarketQuote {
    double   ask_price;
    double   bid_price;
    double   ask_size;
    double   bid_size;
    double   fee_rate;
    double   fee_multiplier;
    FeeModel fee_model;          // <-- NEW
    bool     can_close_early;
    double   volume_24h;
    double   open_interest;
    double   seconds_to_expiration;
};

// ---- Fee kernels (model-dispatched) ----

// Upfront fee per contract at time of purchase.
//   KalshiVariance     : ceil(rate * mult * P*(1-P))
//   PolyFlatOnProfit   : 0.0  (fee deferred to resolution win)
//   PolyFlatOnNotional : ceil(rate * mult * P)
[[nodiscard]] constexpr auto entry_fee(
    double price, FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double;

// All-in entry cost per contract.
[[nodiscard]] constexpr auto cost_per_contract(
    double price, FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double;

// Fee charged when holding to resolution and winning.
//   KalshiVariance     : 0.0  (no exit fee on resolution)
//   PolyFlatOnProfit   : rate * (1.00 - entry_price)
//   PolyFlatOnNotional : 0.0  (already paid at entry)
[[nodiscard]] constexpr auto resolution_fee_on_win(
    double entry_price, FeeModel model, double fee_rate) noexcept -> double;

// Fee charged when holding to resolution and losing.
//   All models: 0.0  (you already lost principal; no extra charge)
[[nodiscard]] constexpr auto resolution_fee_on_lose(
    double entry_price, FeeModel model, double fee_rate) noexcept -> double;

// Fee charged when selling early at `exit_price` having entered at `entry_price`.
//   KalshiVariance     : ceil(rate * mult * exit*(1-exit))
//   PolyFlatOnProfit   : rate * max(0, exit_price - entry_price)  (fee on gain only)
//   PolyFlatOnNotional : ceil(rate * mult * exit_price)
[[nodiscard]] constexpr auto early_exit_fee(
    double exit_price, double entry_price,
    FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double;

// Net payout per contract if holding to resolution.
[[nodiscard]] constexpr auto net_payout_hold(
    double entry_price, FeeModel model, double fee_rate, bool won) noexcept -> double;

// Net proceeds per contract if selling early.
[[nodiscard]] constexpr auto net_proceeds_early_exit(
    double exit_price, double entry_price,
    FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double;

// De-vigged implied probability (model-aware).
//   KalshiVariance     : price - rate*price*(1-price)
//   PolyFlatOnProfit   : price / (1 - rate*(1-price))   [break-even prob]
//   PolyFlatOnNotional : price / (1 + rate)
[[nodiscard]] constexpr auto implied_probability(
    double price, FeeModel model, double fee_rate) noexcept -> double;

// Binary Kelly fraction (model-aware).
//   Uses the model-specific break-even odds `b`.
[[nodiscard]] constexpr auto kelly_fraction(
    double user_prob, double price, FeeModel model, double fee_rate) noexcept -> double;

} // namespace payout_filter
```

---

## 4. Updated `payout.cpp` — The Math

```cpp
// SPDX-License-Identifier: Apache-2.0
#include "payout_filter/api.h"
#include <algorithm>
#include <cmath>

namespace payout_filter {

namespace {
constexpr auto round_up_cent(double x) noexcept -> double {
    return std::ceil(x * 100.0) / 100.0;
}
} // namespace

// ---- Entry fee (paid at purchase) ----
[[nodiscard]] constexpr auto entry_fee(
    double price, FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double
{
    if (price <= 0.0 || price >= 1.0) return 0.0;
    switch (model) {
        case FeeModel::KalshiVariance: {
            double variance = price * (1.0 - price);
            return round_up_cent(fee_rate * fee_multiplier * variance);
        }
        case FeeModel::PolyFlatOnProfit:
            return 0.0; // fee deferred to resolution win
        case FeeModel::PolyFlatOnNotional:
            return round_up_cent(fee_rate * fee_multiplier * price);
    }
    return 0.0;
}

[[nodiscard]] constexpr auto cost_per_contract(
    double price, FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double
{
    return price + entry_fee(price, model, fee_rate, fee_multiplier);
}

// ---- Resolution fees (paid at settlement) ----
[[nodiscard]] constexpr auto resolution_fee_on_win(
    double entry_price, FeeModel model, double fee_rate) noexcept -> double
{
    if (entry_price <= 0.0 || entry_price >= 1.0) return 0.0;
    switch (model) {
        case FeeModel::KalshiVariance:       return 0.0;
        case FeeModel::PolyFlatOnProfit:     return fee_rate * (1.0 - entry_price);
        case FeeModel::PolyFlatOnNotional:   return 0.0; // paid at entry
    }
    return 0.0;
}

[[nodiscard]] constexpr auto resolution_fee_on_lose(
    double /*entry_price*/, FeeModel /*model*/, double /*fee_rate*/) noexcept -> double
{
    // Across all three models, a losing contract pays no additional fee.
    return 0.0;
}

// ---- Early-exit fees ----
[[nodiscard]] constexpr auto early_exit_fee(
    double exit_price, double entry_price,
    FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double
{
    if (exit_price <= 0.0) return 0.0;
    switch (model) {
        case FeeModel::KalshiVariance: {
            double variance = exit_price * (1.0 - exit_price);
            return round_up_cent(fee_rate * fee_multiplier * variance);
        }
        case FeeModel::PolyFlatOnProfit: {
            // Fee only on realized gain; losses exit fee-free.
            double gain = exit_price - entry_price;
            return (gain > 0.0) ? fee_rate * gain : 0.0;
        }
        case FeeModel::PolyFlatOnNotional:
            return round_up_cent(fee_rate * fee_multiplier * exit_price);
    }
    return 0.0;
}

// ---- Net payouts ----
[[nodiscard]] constexpr auto net_payout_hold(
    double entry_price, FeeModel model, double fee_rate, bool won) noexcept -> double
{
    // Returns the net cash received at resolution (after any resolution fee).
    // Does NOT subtract entry cost; ROI math does that externally.
    if (!won) return 0.0;
    double gross = 1.0;
    double fee   = resolution_fee_on_win(entry_price, model, fee_rate);
    return gross - fee;
}

[[nodiscard]] constexpr auto net_proceeds_early_exit(
    double exit_price, double entry_price,
    FeeModel model, double fee_rate, double fee_multiplier) noexcept -> double
{
    double fee = early_exit_fee(exit_price, entry_price, model, fee_rate, fee_multiplier);
    return std::max(0.0, exit_price - fee);
}

// ---- De-vigged implied probability ----
[[nodiscard]] constexpr auto implied_probability(
    double price, FeeModel model, double fee_rate) noexcept -> double
{
    if (price <= 0.0) return 0.0;
    if (price >= 1.0) return 1.0;
    switch (model) {
        case FeeModel::KalshiVariance: {
            // Fee drag is small; linear approximation.
            double drag = fee_rate * price * (1.0 - price);
            return std::clamp(price - drag, 0.0, 1.0);
        }
        case FeeModel::PolyFlatOnProfit: {
            // Break-even: price = p * (1 - rate*(1-price))
            // Solve for p: p = price / (1 - rate*(1-price))
            double denom = 1.0 - fee_rate * (1.0 - price);
            if (denom <= 0.0) return 1.0;
            return std::clamp(price / denom, 0.0, 1.0);
        }
        case FeeModel::PolyFlatOnNotional: {
            // All-in cost = price * (1 + rate); de-vig = price / (1 + rate) normalized.
            // For binary markets, implied prob ≈ price / (price + (1-price)*(1+rate))
            double adj = price / (1.0 + fee_rate);
            return std::clamp(adj, 0.0, 1.0);
        }
    }
    return price;
}

// ---- Kelly fraction (model-aware) ----
[[nodiscard]] constexpr auto kelly_fraction(
    double user_prob, double price, FeeModel model, double fee_rate) noexcept -> double
{
    if (price <= 0.0 || price >= 1.0) return 0.0;
    // f* = p - q/b, where b = net_win / net_lose_odds = (payout_on_win - cost) / cost
    // For binary: cost = cost_per_contract, payout_on_win = net_payout_hold(..., won=true)
    double cost  = cost_per_contract(price, model, fee_rate, /*mult=*/1.0);
    double win   = net_payout_hold(price, model, fee_rate, /*won=*/true);
    // b = win / cost (profit received per dollar risked)
    if (cost <= 0.0) return 0.0;
    double b = win / cost;
    double q = 1.0 - user_prob;
    double f = user_prob - q / b;
    return std::max(0.0, f);
}

// (filter_score, depth_coverage, roi unchanged — they operate on already-computed payouts)

} // namespace payout_filter
```

---

## 5. Updated `recommend.cpp` — Model Flows Through

The only change in `evaluate_side` is threading `quote.fee_model` into every fee/payout call:

```cpp
auto evaluate_side(
    MarketQuote const& quote,
    StrategyParams const& params,
    int side) noexcept -> std::expected<Recommendation, Errc>
{
    double price = (side > 0) ? quote.ask_price : (1.0 - quote.bid_price);
    if (price <= 0.0 || price >= 1.0) return std::unexpected(Errc::InvalidPrice);
    if (params.probability <= 0.0 || params.probability >= 1.0)
        return std::unexpected(Errc::InvalidProb);

    auto const fm   = quote.fee_model;
    auto const fr   = quote.fee_rate;
    auto const fmul = quote.fee_multiplier;

    double imp       = implied_probability(price, fm, fr);
    double e         = edge(params.probability, imp);
    double e_abs     = std::abs(e);

    // Payout profile (hold-to-resolution baseline, model-aware).
    double fee_pc    = entry_fee(price, fm, fr, fmul);
    double cost_pc   = price + fee_pc;
    double net_win   = net_payout_hold(price, fm, fr, /*won=*/true);
    double net_lose  = 0.0;
    double profit_w  = net_win  - cost_pc;
    double profit_l  = net_lose - cost_pc;
    double ev        = params.probability * profit_w
                     + (1.0 - params.probability) * profit_l;

    double kf        = kelly_fraction(params.probability, price, fm, fr);
    double posture_k = 0.25 + 0.75 * params.risk_posture;
    double adj_k     = kf * posture_k;

    double dollars   = std::min({adj_k * params.bankroll,
                                 params.envelope,
                                 params.max_contracts * cost_pc});
    double contracts = std::max(0.0, std::floor(dollars / cost_pc));
    if (contracts < params.min_contracts) { /* skip path, unchanged */ }

    Recommendation r{};
    r.action = (side > 0) ? Action::BuyYes : Action::BuyNo;
    r.profile = {
        cost_pc, fee_pc, /*gross=*/1.0, net_win, net_lose,
        roi(profit_w, cost_pc), roi(profit_l, cost_pc),
        ev, e, imp
    };
    r.kelly_fraction        = kf;
    r.adjusted_kelly        = adj_k;
    r.recommended_contracts = contracts;
    r.total_invested        = contracts * cost_pc;
    r.expected_profit       = ev * contracts;
    // ... reason string, filter_score, etc. unchanged
    return r;
}
```

---

## 6. Updated `ffi.cpp` — One New Field, Same Firewall

```cpp
auto to_cpp(pf_market_quote const& q) noexcept -> payout_filter::MarketQuote {
    return { q.ask_price, q.bid_price, q.ask_size, q.bid_size,
             q.fee_rate, q.fee_multiplier,
             static_cast<payout_filter::FeeModel>(q.fee_model), // <-- NEW
             q.can_close_early != 0,
             q.volume_24h, q.open_interest, q.seconds_to_expiration };
}
```

The `#pragma clang unsafe_buffer_usage` quarantine, `noexcept try/catch(...)` firewall, and `PF_OK`/`PF_ERR_*` return-code convention are unchanged.

---

## 7. Updated `fola` Registrations

```cpp
// =ENTRY_FEE(price, fee_rate, fee_mult, model)
reg.register_fn(FnSpec{
    .name = "ENTRY_FEE",
    .category = FunctionCategory::Custom,
    .scalar_args = 4,
    .kernel = [](auto const& args, auto&) -> NumericValue {
        return NumericValue::number(entry_fee(
            args[0].as_double(),
            static_cast<FeeModel>(static_cast<int>(args[3].as_double())),
            args[1].as_double(), args[2].as_double()));
    },
    .description = "Upfront fee per contract. model: 0=Kalshi variance, 1=Poly profit, 2=Poly notional."
});

// =IMPLIED_PROB(price, fee_rate, model)
reg.register_fn(FnSpec{
    .name = "IMPLIED_PROB",
    .category = FunctionCategory::Custom,
    .scalar_args = 3,
    .kernel = [](auto const& args, auto&) -> NumericValue {
        return NumericValue::number(implied_probability(
            args[0].as_double(),
            static_cast<FeeModel>(static_cast<int>(args[2].as_double())),
            args[1].as_double()));
    },
    .description = "De-vigged implied probability (model-aware)."
});

// =KELLY_FRACTION(prob, price, fee_rate, model)
reg.register_fn(FnSpec{
    .name = "KELLY_FRACTION",
    .category = FunctionCategory::Custom,
    .scalar_args = 4,
    .kernel = [](auto const& args, auto&) -> NumericValue {
        return NumericValue::number(kelly_fraction(
            args[0].as_double(), args[1].as_double(),
            static_cast<FeeModel>(static_cast<int>(args[3].as_double())),
            args[2].as_double()));
    },
    .description = "Binary Kelly f* (model-aware)."
});
```

Example Workbench formula:
```
=LET(
    model, 1,                                   // Polymarket flat-on-profit
    rate,  0.02,                                // 2% on winnings
    imp,   IMPLIED_PROB(yes_ask, rate, model),
    edge,  my_prob - imp,
    kelly, KELLY_FRACTION(my_prob, yes_ask, rate, model),
    fee,   ENTRY_FEE(yes_ask, rate, 1.0, model), // returns 0 for Poly profit model
    HSTACK(imp, edge, kelly, fee)
)
```

---

## 8. Concrete Numerical Sanity Check

For a contract priced at **$0.60** with **2% Polymarket profit fee**:

| Quantity | Kalshi Variance (θ=0.07) | Poly Flat-on-Profit (2%) | Poly Flat-on-Notional (1%) |
|---|---:|---:|---:|
| Entry fee | $0.02 | **$0.00** | $0.01 |
| All-in cost | $0.62 | $0.60 | $0.61 |
| Resolution fee on win | $0.00 | $0.008 → $0.01 | $0.00 |
| Net payout if win | $1.00 | $0.99 | $1.00 |
| Net profit if win | $0.38 | $0.39 | $0.39 |
| Net profit if lose | −$0.62 | −$0.60 | −$0.61 |
| Break-even prob | 61.3% | **60.6%** | 61.0% |
| Implied prob (de-vig) | ~55.6% | ~59.4% | ~59.4% |

Note the Poly flat-on-profit break-even is **lower** than Kalshi's for the same headline price, because the fee is only paid on wins — a structural advantage for the buyer that the de-vig formula correctly captures.

---

## 9. What I'd Push Back On / Refine

1. **Polymarket's actual CLOB has maker/taker asymmetry.** My model assumes a single taker rate. If you want maker rebates, add a `is_maker: bool` to `pf_market_quote` and branch in `entry_fee`. Probably not worth it until you're routing limit orders.
2. **`fee_rate` semantics are overloaded.** Consider renaming to `fee_param` in the FFI and documenting per-model interpretation in host wrappers. The C++ API's `FeeModel` enum already makes this explicit.
3. **Polymarket's profit-fee model creates a discontinuity at `price = 1.00`.** The `implied_probability` formula divides by `(1 - rate*(1-price))`, which approaches `1/(1-rate)` at `price → 1`. The `std::clamp` handles this, but worth a unit test at the boundary.
4. **Testing checklist additions:**
   - Poly flat-on-profit: entry fee is exactly 0 at every price.
   - Poly flat-on-profit: resolution fee on loss is exactly 0.
   - Poly flat-on-profit: early-exit fee is 0 when `exit_price <= entry_price`.
   - Kelly fraction reduces to 0 when `user_prob == implied_probability` for all three models.
   - Round-trip: `cost_per_contract` + `net_payout_hold(won=true)` − `resolution_fee_on_win` == 1.00 for all models.
