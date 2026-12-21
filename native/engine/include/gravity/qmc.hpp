/// @file qmc.hpp
/// @brief Deterministic PRNG (`xoshiro256**` with Common Random Numbers jump),
/// Owen-scrambled Joe-Kuo Sobol low-discrepancy sequences, Acklam/Wichura
/// inverse normal CDF (`normsinv`), and exact Beta-PERT inverse CDF (`beta_inv`).
///
/// @details
/// Subsystem Role:
///   Provides the zero-dependency quasi-Monte Carlo (QMC) and Common Random
///   Numbers (CRN) foundation used by QMC-PERT schedule simulation (§8.2),
///   Mak-Morton-Wood SAA optimality gaps (§6.5), and Sobol sensitivity analysis.
///
/// Arena Lifetime Contract:
///   Every routine in this header is stack-only or operates on caller-owned
///   spans / `ScratchArena` buffers. Zero dynamic heap allocations occur.
///
/// IEEE 754 Invariants:
///   Compiled under `-fno-fast-math` (`Real` = IEEE 754 binary64). Uniforms
///   mapped to inverse CDFs are clamped to `[1e-15, 1 - 1e-15]` to guarantee
///   finite quantiles with zero `NaN` or `+/-Inf`.
#pragma once

#include "gravity/plan_core.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <span>

namespace gravity::plan {

// ============================================================================
// 1. SplitMix64 Seeder & xoshiro256** PRNG with CRN Jump (2^128 Period Split)
// ============================================================================

/// @brief SplitMix64 stateless mixer used solely to expand a 64-bit seed into
/// the 256-bit state of `Xoshiro256StarStar` and to derive Owen-scrambling hashes.
[[nodiscard]] constexpr std::uint64_t splitmix64_next(std::uint64_t& state) noexcept {
    std::uint64_t z = (state += 0x9E3779B97F4A7C15ULL);
    z = (z ^ (z >> 30U)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27U)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31U);
}

/// @brief Deterministic 256-bit `xoshiro256**` PRNG supporting Common Random
/// Numbers (CRN) via non-overlapping 2^128-step `jump()` substreams.
class Xoshiro256StarStar {
  public:
    /// @brief Initializes the 256-bit state from a single 64-bit seed using SplitMix64.
    explicit constexpr Xoshiro256StarStar(std::uint64_t seed) noexcept {
        std::uint64_t sm = seed;
        for (auto& word : s_) {
            word = splitmix64_next(sm);
        }
        // Guard against the degenerate all-zero absorbing state.
        if ((s_[0] | s_[1] | s_[2] | s_[3]) == 0ULL) {
            s_[0] = 0x9E3779B97F4A7C15ULL;
        }
    }

    /// @brief Generates the next 64-bit unsigned pseudorandom integer.
    [[nodiscard]] constexpr std::uint64_t next_u64() noexcept {
        const std::uint64_t result = std::rotl(s_[1] * 5ULL, 7) * 9ULL;
        const std::uint64_t t = s_[1] << 17U;

        s_[2] ^= s_[0];
        s_[3] ^= s_[1];
        s_[1] ^= s_[2];
        s_[0] ^= s_[3];

        s_[2] ^= t;
        s_[3] = std::rotl(s_[3], 45);
        return result;
    }

    /// @brief Generates a uniform IEEE 754 binary64 value in `[0, 1)` using the
    /// top 53 bits for exact equidistribution.
    [[nodiscard]] constexpr Real next_uniform() noexcept {
        // 2^-53 = 1.1102230246251565e-16
        return static_cast<Real>(next_u64() >> 11U) * 0x1.0p-53;
    }

    /// @brief Advances the generator by 2^128 calls to create an independent,
    /// non-overlapping Common Random Numbers (CRN) substream.
    constexpr void jump() noexcept {
        constexpr std::array<std::uint64_t, 4> kJump = {
            0x180ec6d33cfd0abaULL,
            0xd5a61266f0c9392cULL,
            0xa9582618e03fc9aaULL,
            0x39abdc4529b1661cULL,
        };
        std::array<std::uint64_t, 4> acc{0, 0, 0, 0};
        for (std::uint64_t word : kJump) {
            for (int b = 0; b < 64; ++b) {
                if ((word & (1ULL << b)) != 0ULL) {
                    acc[0] ^= s_[0];
                    acc[1] ^= s_[1];
                    acc[2] ^= s_[2];
                    acc[3] ^= s_[3];
                }
                (void)next_u64();
            }
        }
        s_ = acc;
    }

    /// @brief Returns the raw 256-bit internal state for determinism checks.
    [[nodiscard]] constexpr std::array<std::uint64_t, 4> state() const noexcept { return s_; }

  private:
    std::array<std::uint64_t, 4> s_{};
};

// ============================================================================
// 2. Owen-Scrambled Joe-Kuo Sobol Sequence (32-bit, up to 32 dimensions)
// ============================================================================

/// @brief Compact Joe-Kuo Sobol direction-number initializer for one dimension.
struct SobolDimInit {
    /// @brief Degree `s` of the primitive polynomial over GF(2).
    std::uint32_t degree;
    /// @brief Encoded middle coefficients `a` of the primitive polynomial.
    std::uint32_t poly_a;
    /// @brief Initial odd direction numbers `m_1 .. m_s` (unused entries are 0).
    std::array<std::uint32_t, 8> m_init;
};

/// @brief Joe-Kuo (2010) D6 direction-number initializers for dimensions 2..32
/// (dimension 1 uses the Van der Corput base-2 sequence directly).
inline constexpr std::array<SobolDimInit, 31> kJoeKuoDims = {{
    {1, 0, {1}},
    {2, 1, {1, 3}},
    {3, 1, {1, 3, 1}},
    {3, 2, {1, 1, 1}},
    {4, 1, {1, 1, 3, 3}},
    {4, 4, {1, 3, 5, 13}},
    {5, 2, {1, 1, 5, 5, 17}},
    {5, 4, {1, 1, 5, 5, 5}},
    {5, 7, {1, 1, 7, 11, 19}},
    {5, 11, {1, 1, 5, 1, 1}},
    {5, 13, {1, 1, 1, 3, 11}},
    {5, 14, {1, 3, 5, 5, 31}},
    {6, 1, {1, 3, 3, 9, 7, 49}},
    {6, 13, {1, 1, 1, 15, 21, 21}},
    {6, 16, {1, 3, 1, 13, 27, 49}},
    {6, 19, {1, 1, 1, 15, 7, 5}},
    {6, 22, {1, 3, 1, 15, 13, 25}},
    {6, 25, {1, 1, 5, 5, 19, 61}},
    {7, 1, {1, 3, 7, 11, 23, 15, 103}},
    {7, 4, {1, 3, 7, 13, 13, 15, 69}},
    {7, 7, {1, 1, 3, 13, 7, 35, 63}},
    {7, 8, {1, 3, 5, 9, 1, 25, 53}},
    {7, 14, {1, 3, 1, 13, 9, 35, 107}},
    {7, 19, {1, 3, 1, 5, 27, 61, 31}},
    {7, 21, {1, 1, 5, 11, 19, 41, 61}},
    {7, 28, {1, 3, 5, 3, 3, 13, 69}},
    {7, 31, {1, 1, 7, 13, 1, 19, 1}},
    {7, 32, {1, 3, 7, 5, 13, 19, 59}},
    {7, 37, {1, 1, 3, 9, 25, 29, 41}},
    {7, 41, {1, 3, 5, 13, 23, 1, 55}},
    {7, 42, {1, 3, 7, 3, 13, 59, 17}},
}};

/// @brief Reverses all 32 bits of an unsigned 32-bit integer (used by Laine-Karras
/// Owen scrambling).
[[nodiscard]] constexpr std::uint32_t reverse_bits32(std::uint32_t x) noexcept {
    x = ((x & 0x55555555U) << 1U) | ((x >> 1U) & 0x55555555U);
    x = ((x & 0x33333333U) << 2U) | ((x >> 2U) & 0x33333333U);
    x = ((x & 0x0F0F0F0FU) << 4U) | ((x >> 4U) & 0x0F0F0F0FU);
    x = ((x & 0x00FF00FFU) << 8U) | ((x >> 8U) & 0x00FF00FFU);
    return (x << 16U) | (x >> 16U);
}

/// @brief Laine-Karras (2011) hash-based Owen nested uniform scrambling of a
/// 32-bit Sobol coordinate. Preserves the (t, m, s)-net balance property while
/// randomizing every dyadic stratum for unbiased RQMC variance estimation.
[[nodiscard]] constexpr std::uint32_t owen_scramble32(std::uint32_t x,
                                                      std::uint32_t seed) noexcept {
    // Reverse bits so higher-order bits depend only on prefix bits (nested tree).
    x = reverse_bits32(x);
    x += seed;
    x ^= x * 0x6c50b47cU;
    x ^= x * 0xb82f1e52U;
    x ^= x * 0xc7afe638U;
    x ^= x * 0x8d22f6e6U;
    return reverse_bits32(x);
}

/// @brief Randomized Quasi-Monte Carlo (RQMC) Owen-scrambled Joe-Kuo Sobol
/// sequence generator supporting up to 32 dimensions directly (and falling back
/// to CRN-jumped `xoshiro256**` for higher dimensions > 32).
class ScrambledSobolGenerator {
  public:
    /// @brief Maximum native Sobol dimension supported by the embedded Joe-Kuo table.
    static constexpr std::size_t kMaxSobolDims = 32;

    /// @brief Builds the 32x32 direction-number table and per-dimension Owen
    /// scrambling seeds from `seed`. Zero heap allocations.
    explicit ScrambledSobolGenerator(std::uint64_t seed) noexcept : fallback_rng_(seed ^ 0xA5A5A5A5A5A5A5A5ULL) {
        // Dimension 0: Van der Corput base-2 direction numbers V[0][k] = 1 << (31 - k).
        for (std::uint32_t k = 0; k < 32; ++k) {
            dir_[0][k] = 1U << (31U - k);
        }

        // Dimensions 1..31: Joe-Kuo recurrence in scaled 32-bit fixed point.
        for (std::size_t d = 1; d < kMaxSobolDims; ++d) {
            const SobolDimInit& init = kJoeKuoDims[d - 1];
            const std::uint32_t s = init.degree;
            for (std::uint32_t k = 0; k < s; ++k) {
                dir_[d][k] = init.m_init[k] << (31U - k);
            }
            for (std::uint32_t k = s; k < 32; ++k) {
                std::uint32_t v = dir_[d][k - s] ^ (dir_[d][k - s] >> s);
                for (std::uint32_t j = 1; j < s; ++j) {
                    if (((init.poly_a >> (s - 1U - j)) & 1U) != 0U) {
                        v ^= dir_[d][k - j];
                    }
                }
                dir_[d][k] = v;
            }
        }

        // Derive independent 32-bit Owen scramble seeds per dimension via SplitMix64.
        std::uint64_t sm = seed;
        for (std::size_t d = 0; d < kMaxSobolDims; ++d) {
            scramble_seeds_[d] = static_cast<std::uint32_t>(splitmix64_next(sm));
        }
    }

    /// @brief Evaluates the `index`-th Owen-scrambled Sobol coordinate in
    /// dimension `dim` using Gray-code indexing (`index ^ (index >> 1)`).
    ///
    /// @param index Zero-based point index (use `0 .. 2^m - 1` for full balance).
    /// @param dim   Zero-based coordinate dimension.
    /// @return Uniform value clamped to `[1e-15, 1 - 1e-15]` for safe inverse CDFs.
    [[nodiscard]] Real point(std::uint32_t index, std::size_t dim) noexcept {
        if (dim >= kMaxSobolDims) {
            const Real u = fallback_rng_.next_uniform();
            return std::clamp(u, 1e-15, 1.0 - 1e-15);
        }
        // Gray-code index `g = index ^ (index >> 1)` ensures adjacent points differ by 1 bit.
        const std::uint32_t g = index ^ (index >> 1U);
        std::uint32_t x = 0U;
        std::uint32_t bits = g;
        std::uint32_t bit_idx = 0U;
        while (bits != 0U) {
            if ((bits & 1U) != 0U) {
                x ^= dir_[dim][bit_idx];
            }
            bits >>= 1U;
            ++bit_idx;
        }
        const std::uint32_t scrambled = owen_scramble32(x, scramble_seeds_[dim]);
        // Map 32-bit integer to (0, 1) midpoint-shifted and clamped to [1e-15, 1 - 1e-15].
        const Real u = (static_cast<Real>(scrambled) + 0.5) * 0x1.0p-32;
        return std::clamp(u, 1e-15, 1.0 - 1e-15);
    }

  private:
    std::array<std::array<std::uint32_t, 32>, kMaxSobolDims> dir_{};
    std::array<std::uint32_t, kMaxSobolDims> scramble_seeds_{};
    Xoshiro256StarStar fallback_rng_;
};

// ============================================================================
// 3. Acklam Inverse Normal CDF (normsinv) — Relative Error < 1.15e-9 + Halley
// ============================================================================

/// @brief Computes the standard normal quantile $\Phi^{-1}(p)$ using Acklam's
/// rational approximation refined with one Halley step to full binary64 precision.
///
/// @param p Probability in `(0, 1)`; clamped to `[1e-15, 1 - 1e-15]` if out of range.
/// @return Finite standard normal quantile `z` such that $\Phi(z) \approx p$.
[[nodiscard]] inline Real normsinv(Real p) noexcept {
    p = std::clamp(p, 1e-15, 1.0 - 1e-15);

    constexpr Real a1 = -3.969683028665376e+01;
    constexpr Real a2 = 2.209460984245205e+02;
    constexpr Real a3 = -2.759285104469687e+02;
    constexpr Real a4 = 1.383577518672690e+02;
    constexpr Real a5 = -3.066479806614716e+01;
    constexpr Real a6 = 2.506628277459239e+00;

    constexpr Real b1 = -5.447609879822406e+01;
    constexpr Real b2 = 1.615858368580409e+02;
    constexpr Real b3 = -1.556989798598866e+02;
    constexpr Real b4 = 6.680131188771972e+01;
    constexpr Real b5 = -1.328068155288572e+01;

    constexpr Real c1 = -7.784894002430293e-03;
    constexpr Real c2 = -3.223964580411365e-01;
    constexpr Real c3 = -2.400758277161838e+00;
    constexpr Real c4 = -2.549732539343734e+00;
    constexpr Real c5 = 4.374664141464968e+00;
    constexpr Real c6 = 2.938163982698783e+00;

    constexpr Real d1 = 7.784695709041462e-03;
    constexpr Real d2 = 3.224671290700398e-01;
    constexpr Real d3 = 2.445134137142996e+00;
    constexpr Real d4 = 3.754408661907416e+00;

    constexpr Real p_low = 0.02425;
    constexpr Real p_high = 1.0 - p_low;

    Real x = 0.0;
    if (p < p_low) {
        const Real q = std::sqrt(-2.0 * std::log(p));
        x = (((((c1 * q + c2) * q + c3) * q + c4) * q + c5) * q + c6) /
            ((((d1 * q + d2) * q + d3) * q + d4) * q + 1.0);
    } else if (p <= p_high) {
        const Real q = p - 0.5;
        const Real r = q * q;
        x = (((((a1 * r + a2) * r + a3) * r + a4) * r + a5) * r + a6) * q /
            (((((b1 * r + b2) * r + b3) * r + b4) * r + b5) * r + 1.0);
    } else {
        const Real q = std::sqrt(-2.0 * std::log(1.0 - p));
        x = -(((((c1 * q + c2) * q + c3) * q + c4) * q + c5) * q + c6) /
            ((((d1 * q + d2) * q + d3) * q + d4) * q + 1.0);
    }

    // One Halley refinement step using std::erfc to reach ~1e-15 accuracy.
    constexpr Real kInvSqrt2 = 0.70710678118654752440;
    constexpr Real kInvSqrt2Pi = 0.39894228040143267794;
    const Real err = 0.5 * std::erfc(-x * kInvSqrt2) - p;
    const Real u = err / (kInvSqrt2Pi * std::exp(-0.5 * x * x));
    x -= u / (1.0 + 0.5 * x * u);
    return x;
}

// ============================================================================
// 4. Regularized Incomplete Beta & Exact Beta-PERT Inverse CDF
// ============================================================================

/// @brief Evaluates the continued fraction for the regularized incomplete beta
/// function $I_x(a, b)$ using modified Lentz's method.
[[nodiscard]] inline Real betacf(Real a, Real b, Real x) noexcept {
    constexpr int kMaxIter = 200;
    constexpr Real kEps = 3.0e-14;
    constexpr Real kFpMin = 1.0e-300;

    const Real qab = a + b;
    const Real qap = a + 1.0;
    const Real qam = a - 1.0;

    Real c = 1.0;
    Real d = 1.0 - qab * x / qap;
    if (std::abs(d) < kFpMin) {
        d = kFpMin;
    }
    d = 1.0 / d;
    Real h = d;

    for (int m = 1; m <= kMaxIter; ++m) {
        const Real dm = static_cast<Real>(m);
        const Real m2 = 2.0 * dm;

        // Even step.
        Real aa = dm * (b - dm) * x / ((qam + m2) * (a + m2));
        d = 1.0 + aa * d;
        if (std::abs(d) < kFpMin) {
            d = kFpMin;
        }
        c = 1.0 + aa / c;
        if (std::abs(c) < kFpMin) {
            c = kFpMin;
        }
        d = 1.0 / d;
        h *= d * c;

        // Odd step.
        aa = -(a + dm) * (qab + dm) * x / ((a + m2) * (qap + m2));
        d = 1.0 + aa * d;
        if (std::abs(d) < kFpMin) {
            d = kFpMin;
        }
        c = 1.0 + aa / c;
        if (std::abs(c) < kFpMin) {
            c = kFpMin;
        }
        d = 1.0 / d;
        const Real del = d * c;
        h *= del;
        if (std::abs(del - 1.0) <= kEps) {
            break;
        }
    }
    return h;
}

/// @brief Computes the regularized incomplete beta function $I_x(a, b)$ (CDF of
/// $\text{Beta}(a, b)$) for $x \in [0, 1]$ and $a, b > 0$.
[[nodiscard]] inline Real betainc(Real x, Real a, Real b) noexcept {
    if (x <= 0.0) {
        return 0.0;
    }
    if (x >= 1.0) {
        return 1.0;
    }
    const Real ln_beta = std::lgamma(a) + std::lgamma(b) - std::lgamma(a + b);
    const Real bt = std::exp(a * std::log(x) + b * std::log(1.0 - x) - ln_beta);
    // Symmetry transformation ensures rapid convergence of Lentz's continued fraction.
    if (x < (a + 1.0) / (a + b + 2.0)) {
        return bt * betacf(a, b, x) / a;
    }
    return 1.0 - bt * betacf(b, a, 1.0 - x) / b;
}

/// @brief Computes the inverse CDF of $\text{Beta}(a, b)$ at probability `p`
/// using safeguarded Newton-Raphson + bisection bracket.
///
/// @param p Probability in `(0, 1)`.
/// @param a First Beta shape parameter (`a > 0`).
/// @param b Second Beta shape parameter (`b > 0`).
/// @return `x in [0, 1]` such that `betainc(x, a, b) == p` within `1e-12`.
[[nodiscard]] inline Real beta_inv(Real p, Real a, Real b) noexcept {
    if (p <= 0.0) {
        return 0.0;
    }
    if (p >= 1.0) {
        return 1.0;
    }
    const Real ln_beta = std::lgamma(a) + std::lgamma(b) - std::lgamma(a + b);

    // Bracket `[lo, hi]` guarantees monotonic convergence even in extreme tails.
    Real lo = 0.0;
    Real hi = 1.0;
    // Initial guess from Wilson-Hilferty / normal approximation around the mean.
    Real x = a / (a + b);
    if (a > 1.0 && b > 1.0) {
        const Real mu = a / (a + b);
        const Real sd = std::sqrt((a * b) / ((a + b) * (a + b) * (a + b + 1.0)));
        const Real z = normsinv(p);
        x = std::clamp(mu + z * sd, 1e-6, 1.0 - 1e-6);
    }

    for (int iter = 0; iter < 64; ++iter) {
        const Real fx = betainc(x, a, b) - p;
        if (fx < 0.0) {
            lo = x;
        } else {
            hi = x;
        }
        if (std::abs(fx) < 1e-12 || (hi - lo) < 1e-12) {
            break;
        }
        // Safeguarded Newton step using the Beta PDF in log space to prevent overflow.
        const Real log_pdf = (a - 1.0) * std::log(x) + (b - 1.0) * std::log(1.0 - x) - ln_beta;
        const Real pdf = std::exp(log_pdf);
        Real x_next = 0.5 * (lo + hi);
        if (pdf > 1e-300) {
            const Real cand = x - fx / pdf;
            if (cand > lo && cand < hi) {
                x_next = cand;
            }
        }
        x = x_next;
    }
    return x;
}

/// @brief Maps a uniform variate `u in (0, 1)` to a three-point Beta-PERT duration
/// with optimistic `a`, most-likely `m`, and pessimistic `b` (`a <= m <= b`).
///
/// @details
/// Shape parameters $\alpha = 1 + 4 \frac{m - a}{b - a}$ and
/// $\beta = 1 + 4 \frac{b - m}{b - a}$ reproduce the classical PERT mean
/// $\mu = \frac{a + 4m + b}{6}$ exactly. When $a == b$, returns $a$ directly.
[[nodiscard]] inline Real pert_beta_inv(Real u, Real a, Real m, Real b) noexcept {
    if (b <= a) {
        return a;
    }
    const Real span = b - a;
    const Real alpha = 1.0 + 4.0 * (m - a) / span;
    const Real beta = 1.0 + 4.0 * (b - m) / span;
    return a + span * beta_inv(std::clamp(u, 1e-15, 1.0 - 1e-15), alpha, beta);
}

}  // namespace gravity::plan
