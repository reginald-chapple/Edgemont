/**
 * @file abi.cpp
 * @brief Implementation of core C ABI version and diagnostic status entry points.
 *
 * @section overview Purpose
 * Implements the foundational ABI metadata and diagnostic string functions
 * declared in `wheel_math/abi.h`, while verifying at compile time that
 * header-only Boost.Math is properly resolved in the build environment.
 */

// SF.5: Include our own public header first to prove standalone compilability.
#include "wheel_math/abi.h"
#include "wheel_math/validation.hpp"

#include <boost/math/special_functions/beta.hpp>
#include <boost/version.hpp>

#include <cstdint>

namespace {

// Compile-time guard verifying Boost.Math headers are genuinely linked into the build.
static_assert(BOOST_VERSION >= 107500, "Wheel Math requires Boost >= 1.75.0");

#if defined(WHEEL_MATH_VERSION_MAJOR)
constexpr std::uint32_t abi_version_major = static_cast<std::uint32_t>(WHEEL_MATH_VERSION_MAJOR);
#else
constexpr std::uint32_t abi_version_major = 0U;
#endif

#if defined(WHEEL_MATH_VERSION_MINOR)
constexpr std::uint32_t abi_version_minor = static_cast<std::uint32_t>(WHEEL_MATH_VERSION_MINOR);
#else
constexpr std::uint32_t abi_version_minor = 1U;
#endif

#if defined(WHEEL_MATH_VERSION_PATCH)
constexpr std::uint32_t abi_version_patch = static_cast<std::uint32_t>(WHEEL_MATH_VERSION_PATCH);
#else
constexpr std::uint32_t abi_version_patch = 0U;
#endif

} // namespace

extern "C" {

WHEEL_API wheel_status_t WHEEL_CALL wheel_math_get_abi_version(wheel_abi_version_t* out_version) WHEEL_NOEXCEPT {
    return wheel::math::detail::ffi_guard([out_version]() -> wheel_status_t {
        if (out_version == nullptr) {
            return WHEEL_ERR_NULL_POINTER;
        }

        out_version->major = abi_version_major;
        out_version->minor = abi_version_minor;
        out_version->patch = abi_version_patch;
        out_version->boost_version = static_cast<std::uint32_t>(BOOST_VERSION);
        return WHEEL_OK;
    });
}

WHEEL_API const char* WHEEL_CALL wheel_math_status_message(wheel_status_t status) WHEEL_NOEXCEPT {
    switch (status) {
        case WHEEL_OK:
            return "Success";
        case WHEEL_ERR_NULL_POINTER:
            return "Null pointer argument passed to native math engine";
        case WHEEL_ERR_INVALID_ARGUMENT:
            return "Invalid argument (NaN, infinity, empty span, or structural mismatch)";
        case WHEEL_ERR_DOMAIN:
            return "Parameter outside mathematical domain for the requested model";
        case WHEEL_ERR_BUFFER_TOO_SMALL:
            return "Caller-supplied output buffer is too small for the requested result";
        case WHEEL_ERR_NON_CONVERGENT:
            return "Numerical series or quadrature did not converge within safety bounds";
        case WHEEL_ERR_NOT_POSITIVE_DEFINITE:
            return "Covariance or scale matrix is not symmetric positive definite";
        case WHEEL_ERR_NUMERICAL_OVERFLOW:
            return "Floating-point overflow or underflow encountered during evaluation";
        case WHEEL_ERR_INTERNAL:
            return "Internal native math engine failure";
        default:
            return "Unknown Wheel Math status code";
    }
}

} // extern "C"
