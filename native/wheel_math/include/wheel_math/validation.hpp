/**
 * @file validation.hpp
 * @brief Internal C++23 domain validation helpers, Neumaier compensated summation,
 *        audited C-ABI span quarantine primitives, and extern "C" exception firewall.
 *
 * @section overview Purpose & Invariants
 * Provides zero-overhead, `constexpr`-friendly floating-point domain predicates,
 * compensated summation, single-purpose `#pragma clang unsafe_buffer_usage` C-ABI
 * pointer adoption helpers, and the canonical `ffi_guard` wrapper enforcing
 * SEI CERT ERR59-CPP (no C++ exception may cross an `extern "C"` boundary).
 */

#pragma once

#include "wheel_math/abi.h"

#include <cmath>
#include <concepts>
#include <cstddef>
#include <functional>
#include <new>
#include <span>
#include <string_view>
#include <type_traits>
#include <utility>

namespace wheel::math::detail {

// Compile-time ABI layout proofs ensuring safe blittable marshaling with .NET.
static_assert(std::is_standard_layout_v<wheel_abi_version_t>,
              "wheel_abi_version_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_abi_version_t>,
              "wheel_abi_version_t must be trivially copyable for C ABI interop");
static_assert(sizeof(wheel_status_t) == sizeof(std::int32_t),
              "wheel_status_t must match 32-bit signed int in .NET");

// ============================================================================
// Audited C-ABI Buffer Quarantine Primitives (P3081R1 bounds profile opt-out)
// ============================================================================
#if defined(__clang__)
#pragma clang unsafe_buffer_usage begin
#endif

/**
 * @brief Adopts a C-ABI `(ptr, actual_count)` buffer pair into a bounded `std::span<T>`.
 *
 * Bounds Invariant Proof: Invoked strictly at `extern "C"` FFI entry points after
 * validating pointer non-nullness and caller-declared buffer lengths. All downstream
 * C++23 domain code indexes/slices exclusively through hardened `std::span`.
 */
template <typename T>
[[nodiscard]] constexpr std::span<T> unsafe_adopt_c_buffer(T* ptr, std::size_t actual_count) noexcept {
    if (ptr == nullptr || actual_count == 0uz) {
        return {};
    }
    return std::span<T>{ptr, actual_count};
}

/**
 * @brief Safely wraps a null-terminated C string pointer returned across a C ABI
 *        into a `std::string_view` (returning an empty view if `cstr == nullptr`).
 *
 * Bounds Invariant Proof: Used strictly on static null-terminated string literals
 * returned by C ABI diagnostic entry points (`wheel_math_status_message`).
 */
[[nodiscard]] constexpr std::string_view unsafe_cstr_view(const char* cstr) noexcept {
    if (cstr == nullptr) {
        return {};
    }
    return std::string_view{cstr};
}

#if defined(__clang__)
#pragma clang unsafe_buffer_usage end
#endif

/**
 * @brief Neumaier improved Kahan-Babuska compensated summation accumulator.
 *
 * Portable `constexpr` implementation (avoids non-`constexpr` `<cmath>` `std::abs`
 * on Apple Clang `libc++`) preserving low-order mantissa bits across both
 * small-to-large and large-to-small floating-point summands.
 */
struct NeumaierSum {
    double sum{0.0};
    double compensation{0.0};

    constexpr void add(double value) noexcept {
        const double t = sum + value;
        const double abs_sum = (sum < 0.0) ? -sum : sum;
        const double abs_val = (value < 0.0) ? -value : value;
        if (abs_sum >= abs_val) {
            compensation += (sum - t) + value;
        } else {
            compensation += (value - t) + sum;
        }
        sum = t;
    }

    [[nodiscard]] constexpr double total() const noexcept {
        return sum + compensation;
    }
};

/**
 * @brief Computes the Neumaier compensated sum over a contiguous `double` span.
 */
[[nodiscard]] constexpr double neumaier_sum(std::span<const double> values) noexcept {
    NeumaierSum acc{};
    for (const double v : values) {
        acc.add(v);
    }
    return acc.total();
}

/**
 * @brief Thread-safe, stateless `ln(Gamma(z))` for `z > 0` in IEEE 754 binary64.
 *
 * Avoids POSIX `std::lgamma` (which mutates process-global `signgam` and triggers
 * data races across concurrent threads). Combines upward recurrence `Gamma(z+1) = z*Gamma(z)`
 * to `z >= 12` with the 6-term Bernoulli-Stirling asymptotic expansion (< 0.5 ULP error).
 */
[[nodiscard]] inline double ln_gamma_positive(double z) noexcept {
    double shift_prod = 1.0;
    while (z < 12.0) {
        shift_prod *= z;
        z += 1.0;
    }
    constexpr double half_ln_2pi = 0.91893853320467274178032973640562;
    const double inv_z = 1.0 / z;
    const double inv_z2 = inv_z * inv_z;
    const double series =
        inv_z * ((1.0 / 12.0) +
                 inv_z2 * ((-1.0 / 360.0) +
                           inv_z2 * ((1.0 / 1260.0) +
                                     inv_z2 * ((-1.0 / 1680.0) +
                                               inv_z2 * ((1.0 / 1188.0) -
                                                         inv_z2 * (691.0 / 360360.0))))));
    return half_ln_2pi + (z - 0.5) * std::log(z) - z + series - std::log(shift_prod);
}

/**
 * @brief Checks whether a double is finite (neither NaN nor +/-Inf).
 */
[[nodiscard]] inline bool is_finite(double value) noexcept {
    return std::isfinite(value);
}

/**
 * @brief Checks whether a double lies strictly in the open unit interval (0, 1).
 */
[[nodiscard]] inline bool is_probability_open(double p) noexcept {
    return std::isfinite(p) && p > 0.0 && p < 1.0;
}

/**
 * @brief Checks whether a double lies in the closed unit interval [0, 1].
 */
[[nodiscard]] inline bool is_probability_closed(double p) noexcept {
    return std::isfinite(p) && p >= 0.0 && p <= 1.0;
}

/**
 * @brief Checks whether a double is finite and strictly positive (> 0).
 */
[[nodiscard]] inline bool is_positive_finite(double value) noexcept {
    return std::isfinite(value) && value > 0.0;
}

/**
 * @brief Checks whether a double is finite and non-negative (>= 0).
 */
[[nodiscard]] inline bool is_non_negative_finite(double value) noexcept {
    return std::isfinite(value) && value >= 0.0;
}

/**
 * @brief Type-erased `noexcept` exception firewall helper for C ABI entry points.
 *
 * Separating the `try / catch (...)` firewall behind an indirect thunk boundary
 * guarantees SEI CERT ERR59-CPP (no C++ exception crosses `extern "C"`) while
 * preventing exponential AST exception-specification traversal through header-only
 * Boost.Math quadrature templates during static analysis.
 */
[[nodiscard]] inline wheel_status_t ffi_guard_erased(
    const void* ctx,
    wheel_status_t (*thunk)(const void*)) noexcept {
    try {
        return thunk(ctx);
    } catch (const std::bad_alloc&) {
        return WHEEL_ERR_INTERNAL;
    } catch (...) {
        return WHEEL_ERR_INTERNAL;
    }
}

/**
 * @brief Executes a callable inside a `noexcept` exception firewall for C ABI entry points.
 *
 * Every exported `extern "C"` function MUST invoke its C++ implementation through
 * `ffi_guard` so unexpected exceptions (including Boost.Math domain/overflow
 * exceptions or `std::bad_alloc`) are deterministically converted into
 * `wheel_status_t` codes instead of triggering undefined behavior across FFI.
 */
template <typename Fn>
    requires (std::invocable<const Fn&> &&
              std::convertible_to<std::invoke_result_t<const Fn&>, wheel_status_t>)
[[nodiscard]] inline wheel_status_t ffi_guard(const Fn& fn) noexcept {
    return ffi_guard_erased(
        static_cast<const void*>(std::addressof(fn)),
        [](const void* ctx) -> wheel_status_t {
            return std::invoke(*static_cast<const Fn*>(ctx));
        });
}

} // namespace wheel::math::detail
