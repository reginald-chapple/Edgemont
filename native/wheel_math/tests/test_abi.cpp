/**
 * @file test_abi.cpp
 * @brief Native C++23 smoke and safety tests for the Slice 0 C ABI harness.
 *
 * Verifies:
 * 1. Valid `wheel_math_get_abi_version` output and Boost.Math presence.
 * 2. Null-pointer guard (`WHEEL_ERR_NULL_POINTER`).
 * 3. Diagnostic strings for every defined status code and out-of-range sentinel.
 * 4. Floating-point domain predicate edge cases (`NaN`, `+/-Inf`, boundaries).
 */

#include "wheel_math/abi.h"
#include "wheel_math/validation.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <limits>
#include <stdexcept>

namespace {

int g_failures = 0;

void expect(bool condition, const char* expr, int line) {
    if (!condition) {
        std::fprintf(stderr, "FAIL [line %d]: %s\n", line, expr);
        ++g_failures;
    }
}

#define WHEEL_EXPECT(expr) expect((expr), #expr, __LINE__)

void test_abi_version_and_null_guard() {
    WHEEL_EXPECT(wheel_math_get_abi_version(nullptr) == WHEEL_ERR_NULL_POINTER);

    wheel_abi_version_t version{};
    const wheel_status_t status = wheel_math_get_abi_version(&version);
    WHEEL_EXPECT(status == WHEEL_OK);
    WHEEL_EXPECT(version.major == 0U);
    WHEEL_EXPECT(version.minor == 1U);
    WHEEL_EXPECT(version.patch == 0U);
    WHEEL_EXPECT(version.boost_version >= 107500U);
}

void test_status_messages() {
    const wheel_status_t codes[] = {
        WHEEL_OK,
        WHEEL_ERR_NULL_POINTER,
        WHEEL_ERR_INVALID_ARGUMENT,
        WHEEL_ERR_DOMAIN,
        WHEEL_ERR_BUFFER_TOO_SMALL,
        WHEEL_ERR_NON_CONVERGENT,
        WHEEL_ERR_NOT_POSITIVE_DEFINITE,
        WHEEL_ERR_NUMERICAL_OVERFLOW,
        WHEEL_ERR_INTERNAL,
    };

    for (const wheel_status_t code : codes) {
        const char* msg = wheel_math_status_message(code);
        WHEEL_EXPECT(msg != nullptr);
        WHEEL_EXPECT(std::strlen(msg) > 0U);
    }

    const char* unknown = wheel_math_status_message(static_cast<wheel_status_t>(9999));
    WHEEL_EXPECT(unknown != nullptr);
    WHEEL_EXPECT(std::strcmp(unknown, "Unknown Wheel Math status code") == 0);
}

void test_validation_predicates_and_ffi_guard() {
    using namespace wheel::math::detail;

    const double nan = std::numeric_limits<double>::quiet_NaN();
    const double inf = std::numeric_limits<double>::infinity();

    WHEEL_EXPECT(is_finite(0.0));
    WHEEL_EXPECT(!is_finite(nan));
    WHEEL_EXPECT(!is_finite(inf));
    WHEEL_EXPECT(!is_finite(-inf));

    WHEEL_EXPECT(is_probability_open(0.5));
    WHEEL_EXPECT(!is_probability_open(0.0));
    WHEEL_EXPECT(!is_probability_open(1.0));
    WHEEL_EXPECT(!is_probability_open(nan));

    WHEEL_EXPECT(is_probability_closed(0.0));
    WHEEL_EXPECT(is_probability_closed(1.0));
    WHEEL_EXPECT(!is_probability_closed(-0.0001));
    WHEEL_EXPECT(!is_probability_closed(1.0001));

    WHEEL_EXPECT(is_positive_finite(1e-12));
    WHEEL_EXPECT(!is_positive_finite(0.0));
    WHEEL_EXPECT(!is_positive_finite(-1.0));

    WHEEL_EXPECT(is_non_negative_finite(0.0));
    WHEEL_EXPECT(!is_non_negative_finite(-1e-12));

    // Verify exception firewall translates thrown C++ exceptions into WHEEL_ERR_INTERNAL.
    const wheel_status_t guarded = ffi_guard([]() -> wheel_status_t {
        throw std::runtime_error("simulated internal error");
    });
    WHEEL_EXPECT(guarded == WHEEL_ERR_INTERNAL);
}

} // namespace

int main() {
    test_abi_version_and_null_guard();
    test_status_messages();
    test_validation_predicates_and_ffi_guard();

    if (g_failures > 0) {
        std::fprintf(stderr, "wheel_math_tests: %d failure(s)\n", g_failures);
        return 1;
    }

    std::printf("wheel_math_tests: all Slice 0 ABI tests passed.\n");
    return 0;
}
