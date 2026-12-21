/**
 * @file abi.h
 * @brief Portable C99/C++23 extern "C" ABI contract for the Wheel Math Engine.
 *
 * @section overview Architectural Role & Data Flow
 * This header defines the stable Hourglass C ABI boundary between the native
 * C++23 mathematical library (implementing `docs/Prediction Market Probability Models.pdf`)
 * and managed .NET 10 callers (`Wheel.Math.Interop` via `[LibraryImport]`).
 *
 * @verbatim
 *   [.NET 10 / C# Domain Service]
 *          |  (validated primitives / spans / sequential structs)
 *          v  [LibraryImport("wheel_math")]  (cdecl, DisableRuntimeMarshalling)
 *   [extern "C" Hourglass ABI (abi.h)]  <-- noexcept + try/catch(...) firewall
 *          |  (domain validation, finite checks, buffer capacity checks)
 *          v
 *   [C++23 + Boost.Math Kernels]        <-- stateless, thread-safe, re-entrant
 * @endverbatim
 *
 * @section guarantees ABI, Memory & Thread-Safety Guarantees
 * - **Exception Firewall:** No C++ exception ever crosses this boundary; all
 *   failures are translated into explicit `wheel_status_t` status codes.
 * - **Stateless & Re-Entrant:** Exported functions hold zero mutable global
 *   state and may be invoked concurrently from arbitrary ASP.NET Core threads.
 * - **Caller-Owned Buffers:** All output structs and arrays are allocated and
 *   owned by the caller. Native code never transfers heap ownership across the
 *   FFI boundary unless explicitly paired with a dedicated destroy function.
 * - **Symbol Visibility:** Built with `-fvisibility=hidden` on POSIX and
 *   `__declspec(dllexport)` on Windows so only `WHEEL_API` symbols are exported.
 */

#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
#  define WHEEL_NOEXCEPT noexcept
#else
#  define WHEEL_NOEXCEPT
#endif

#if defined(_WIN32) || defined(__CYGWIN__)
#  if defined(WHEEL_MATH_EXPORTS)
#    define WHEEL_API __declspec(dllexport)
#  else
#    define WHEEL_API __declspec(dllimport)
#  endif
#  define WHEEL_CALL __cdecl
#else
#  if defined(__GNUC__) || defined(__clang__)
#    define WHEEL_API __attribute__((visibility("default")))
#  else
#    define WHEEL_API
#  endif
#  define WHEEL_CALL
#endif

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Status code type returned by every Wheel Math C ABI entry point.
 *
 * Defined explicitly as `int32_t` (rather than a C `enum` whose width is
 * implementation-defined and whose C++ valid-value range is restricted) to
 * guarantee identical 32-bit layout across C, C++, and C# (`enum WheelStatus : int`)
 * and to ensure out-of-range status values never trigger C++ enum UB.
 */
typedef int32_t wheel_status_t;

/**
 * @brief Named status code constants for `wheel_status_t`.
 */
// NOLINTNEXTLINE(cppcoreguidelines-use-enum-class,performance-enum-size) -- C99 extern "C" ABI status constants paired with int32_t typedef
enum wheel_status_code {
    /** Operation completed successfully and all output buffers are valid. */
    WHEEL_OK = 0,
    /** A required input or output pointer parameter was NULL. */
    WHEEL_ERR_NULL_POINTER = 1,
    /** An argument failed basic structural validation (e.g., NaN, Inf, zero length, unsorted bounds). */
    WHEEL_ERR_INVALID_ARGUMENT = 2,
    /** A parameter violated the mathematical domain of the selected model (e.g., p not in (0, 1)). */
    WHEEL_ERR_DOMAIN = 3,
    /** Caller-supplied output buffer length was smaller than required for the result. */
    WHEEL_ERR_BUFFER_TOO_SMALL = 4,
    /** Iterative series or numerical quadrature failed to converge within safety bounds. */
    WHEEL_ERR_NON_CONVERGENT = 5,
    /** A covariance or scale matrix failed symmetry or positive-definiteness checks (Cholesky). */
    WHEEL_ERR_NOT_POSITIVE_DEFINITE = 6,
    /** Intermediate computation encountered floating-point overflow or underflow. */
    WHEEL_ERR_NUMERICAL_OVERFLOW = 7,
    /** Unexpected internal failure (e.g., out-of-memory caught at the FFI firewall). */
    WHEEL_ERR_INTERNAL = 255
};

/**
 * @brief Semantic ABI version and underlying Boost version metadata.
 *
 * Layout is guaranteed standard-layout and trivially copyable for direct
 * blittable marshaling into C# `[StructLayout(LayoutKind.Sequential)]`.
 */
typedef struct wheel_abi_version_t {
    /** Major ABI version; increments on breaking C ABI changes. */
    uint32_t major;
    /** Minor ABI version; increments on backwards-compatible model additions. */
    uint32_t minor;
    /** Patch ABI version; increments on bug fixes and numerical refinements. */
    uint32_t patch;
    /** Encoded Boost version (`BOOST_VERSION`, e.g., 108700 for Boost 1.87.0). */
    uint32_t boost_version;
} wheel_abi_version_t;

/**
 * @brief Retrieves the compiled Wheel Math native ABI and Boost.Math versions.
 *
 * @param[out] out_version Caller-allocated pointer receiving version metadata.
 *                         Must not be NULL.
 * @return `WHEEL_OK` on success, or `WHEEL_ERR_NULL_POINTER` if `out_version` is NULL.
 */
WHEEL_API wheel_status_t WHEEL_CALL wheel_math_get_abi_version(wheel_abi_version_t* out_version) WHEEL_NOEXCEPT;

/**
 * @brief Returns a static, null-terminated UTF-8 diagnostic description for a status code.
 *
 * @param[in] status A `wheel_status_t` value returned by a Wheel Math function.
 * @return Pointer to a static read-only string literal (never NULL, never freed by caller).
 */
WHEEL_API const char* WHEEL_CALL wheel_math_status_message(wheel_status_t status) WHEEL_NOEXCEPT;

#ifdef __cplusplus
} /* extern "C" */
#endif
