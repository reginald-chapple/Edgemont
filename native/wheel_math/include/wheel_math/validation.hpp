/**
 * @file validation.hpp
 * @brief Internal C++23 domain validation helpers and extern "C" exception firewall.
 *
 * @section overview Purpose & Invariants
 * Provides zero-overhead, `constexpr`-friendly floating-point domain predicates
 * and the canonical `ffi_guard` wrapper that enforces the non-negotiable FFI
 * invariant: no C++ exception may ever propagate across an `extern "C"` boundary
 * (SEI CERT ERR59-CPP).
 *
 * @section guarantees Safety & Verification
 * - All predicates handle `NaN` safely by returning `false` (using `std::isfinite`
 *   and explicit comparisons that evaluate to `false` on `NaN`).
 * - Compile-time `static_assert`s enforce standard-layout and trivial-copyability
 *   of all exported C ABI structs.
 */

#ifndef WHEEL_MATH_VALIDATION_HPP
#define WHEEL_MATH_VALIDATION_HPP

#include "wheel_math/abi.h"

#include <cmath>
#include <new>
#include <type_traits>

namespace wheel::math::detail {

// Compile-time ABI layout proofs ensuring safe blittable marshaling with .NET.
static_assert(std::is_standard_layout_v<wheel_abi_version_t>,
              "wheel_abi_version_t must have standard layout for C ABI interop");
static_assert(std::is_trivially_copyable_v<wheel_abi_version_t>,
              "wheel_abi_version_t must be trivially copyable for C ABI interop");
static_assert(sizeof(wheel_status_t) == sizeof(int32_t),
              "wheel_status_t must match 32-bit signed int in .NET");

/**
 * @brief Checks whether a double is finite (neither NaN nor +/-Inf).
 *
 * @param value Scalar floating-point input.
 * @return `true` if `value` is finite; `false` for NaN or infinity.
 */
[[nodiscard]] inline bool is_finite(double value) noexcept {
    return std::isfinite(value);
}

/**
 * @brief Checks whether a double lies strictly in the open unit interval (0, 1).
 *
 * Used for fair odds bijections, Log5 win rates, and open-simplex interiors
 * (PDF Section 2.6).
 *
 * @param p Candidate probability.
 * @return `true` if `p` is finite and `0.0 < p < 1.0`.
 */
[[nodiscard]] inline bool is_probability_open(double p) noexcept {
    return std::isfinite(p) && p > 0.0 && p < 1.0;
}

/**
 * @brief Checks whether a double lies in the closed unit interval [0, 1].
 *
 * @param p Candidate probability.
 * @return `true` if `p` is finite and `0.0 <= p <= 1.0`.
 */
[[nodiscard]] inline bool is_probability_closed(double p) noexcept {
    return std::isfinite(p) && p >= 0.0 && p <= 1.0;
}

/**
 * @brief Checks whether a double is finite and strictly positive (> 0).
 *
 * Used for scales, volatilities, horizons, dispersion parameters, and worths.
 *
 * @param value Candidate positive parameter.
 * @return `true` if `value` is finite and `value > 0.0`.
 */
[[nodiscard]] inline bool is_positive_finite(double value) noexcept {
    return std::isfinite(value) && value > 0.0;
}

/**
 * @brief Checks whether a double is finite and non-negative (>= 0).
 *
 * @param value Candidate non-negative parameter.
 * @return `true` if `value` is finite and `value >= 0.0`.
 */
[[nodiscard]] inline bool is_non_negative_finite(double value) noexcept {
    return std::isfinite(value) && value >= 0.0;
}

/**
 * @brief Executes a callable inside a noexcept exception firewall for C ABI entry points.
 *
 * Every exported `extern "C"` function MUST invoke its C++ implementation through
 * `ffi_guard` so unexpected exceptions (including Boost.Math domain/overflow
 * exceptions or `std::bad_alloc`) are deterministically converted into
 * `wheel_status_t` codes instead of triggering undefined behavior across FFI.
 *
 * @tparam Fn Invocable returning `wheel_status_t`.
 * @param fn Callable implementing the native kernel.
 * @return Status code returned by `fn`, or an error code if an exception was caught.
 */
template <typename Fn>
[[nodiscard]] inline wheel_status_t ffi_guard(Fn&& fn) noexcept {
    try {
        return fn();
    } catch (const std::bad_alloc&) {
        return WHEEL_ERR_INTERNAL;
    } catch (...) {
        return WHEEL_ERR_INTERNAL;
    }
}

} // namespace wheel::math::detail

#endif // WHEEL_MATH_VALIDATION_HPP
