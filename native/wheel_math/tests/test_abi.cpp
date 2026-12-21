/**
 * @file test_abi.cpp
 * @brief Native C++23 smoke, constexpr oracle, and safety tests for the Slice 0 C ABI harness.
 *
 * Verifies:
 * 1. Valid `wheel_math_get_abi_version` output and Boost.Math presence.
 * 2. Null-pointer guard (`WHEEL_ERR_NULL_POINTER`).
 * 3. Diagnostic strings for every defined status code and out-of-range sentinel.
 * 4. Floating-point domain predicate edge cases (`NaN`, `+/-Inf`, boundaries).
 * 5. Compile-time `constexpr` UB/accuracy oracle for Neumaier compensated summation
 *    and C-ABI buffer quarantine helpers.
 */

#include "test_harness.hpp"
#include "wheel_math/abi.h"
#include "wheel_math/validation.hpp"

#include <array>
#include <limits>
#include <print>
#include <stdexcept>

namespace {

using wheel::test::expect;

consteval bool verify_constexpr_neumaier_and_quarantine() {
    constexpr std::array<double, 4> summands{1.0, 1e-16, -1.0, 1e-16};
    constexpr double total = wheel::math::detail::neumaier_sum(summands);
    if (total < 1.9e-16 || total > 2.1e-16) {
        return false;
    }

    const auto empty_buf = wheel::math::detail::unsafe_adopt_c_buffer<const double>(nullptr, 4uz);
    if (!empty_buf.empty()) {
        return false;
    }

    const auto zero_len_buf = wheel::math::detail::unsafe_adopt_c_buffer<const double>(summands.data(), 0uz);
    if (!zero_len_buf.empty()) {
        return false;
    }

    const auto empty_sv = wheel::math::detail::unsafe_cstr_view(nullptr);
    return empty_sv.empty();
}

static_assert(verify_constexpr_neumaier_and_quarantine(),
              "constexpr Neumaier summation and C-ABI quarantine invariants must hold");

void test_abi_version_and_null_guard() {
    expect(wheel_math_get_abi_version(nullptr) == WHEEL_ERR_NULL_POINTER);

    wheel_abi_version_t version{};
    const wheel_status_t status = wheel_math_get_abi_version(&version);
    expect(status == WHEEL_OK);
    expect(version.major == 0U);
    expect(version.minor == 1U);
    expect(version.patch == 0U);
    expect(version.boost_version >= 107500U);
}

void test_status_messages() {
    constexpr std::array<wheel_status_t, 9> codes{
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
        const char* const msg = wheel_math_status_message(code);
        expect(msg != nullptr);
        expect(!wheel::math::detail::unsafe_cstr_view(msg).empty());
    }

    // 15 lies within the ISO C++23 [0, 15] bit-range of {0..8} unscoped enum while exercising default:.
    const char* const unknown = wheel_math_status_message(static_cast<wheel_status_t>(15));
    expect(unknown != nullptr);
    expect(wheel::math::detail::unsafe_cstr_view(unknown) == "Unknown Wheel Math status code");
}

void test_validation_predicates_and_ffi_guard() {
    using wheel::math::detail::ffi_guard;
    using wheel::math::detail::is_finite;
    using wheel::math::detail::is_non_negative_finite;
    using wheel::math::detail::is_positive_finite;
    using wheel::math::detail::is_probability_closed;
    using wheel::math::detail::is_probability_open;

    const double nan = std::numeric_limits<double>::quiet_NaN();
    const double inf = std::numeric_limits<double>::infinity();

    expect(is_finite(0.0));
    expect(!is_finite(nan));
    expect(!is_finite(inf));
    expect(!is_finite(-inf));

    expect(is_probability_open(0.5));
    expect(!is_probability_open(0.0));
    expect(!is_probability_open(1.0));
    expect(!is_probability_open(nan));

    expect(is_probability_closed(0.0));
    expect(is_probability_closed(1.0));
    expect(!is_probability_closed(-0.0001));
    expect(!is_probability_closed(1.0001));

    expect(is_positive_finite(1e-12));
    expect(!is_positive_finite(0.0));
    expect(!is_positive_finite(-1.0));

    expect(is_non_negative_finite(0.0));
    expect(!is_non_negative_finite(-1e-12));

    // Verify exception firewall translates thrown C++ exceptions into WHEEL_ERR_INTERNAL.
    const wheel_status_t guarded = ffi_guard([]() -> wheel_status_t {
        throw std::runtime_error("simulated internal error");
    });
    expect(guarded == WHEEL_ERR_INTERNAL);
}

} // namespace

int main() {
    try {
        test_abi_version_and_null_guard();
        test_status_messages();
        test_validation_predicates_and_ffi_guard();
        std::println("wheel_math_tests: all Slice 0 ABI tests passed.");
        return 0;
    } catch (...) {
        return 1;
    }
}
