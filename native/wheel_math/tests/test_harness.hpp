/**
 * @file test_harness.hpp
 * @brief Zero-global-state, thread-safe C++23 test assertion helpers for wheel_math.
 */

#pragma once

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <print>
#include <source_location>
#include <string_view>

namespace wheel::test {

inline void expect(bool condition,
                   std::string_view message = "expectation failed",
                   std::source_location loc = std::source_location::current()) noexcept {
    if (!condition) {
        try {
            std::println(stderr, "FAIL [line {}]: {}", loc.line(), message);
        } catch (...) {
            std::abort();
        }
        std::abort();
    }
}

inline void expect_near(double actual,
                        double expected,
                        double tol,
                        std::string_view message = "numeric tolerance failed",
                        std::source_location loc = std::source_location::current()) noexcept {
    if (!std::isfinite(actual) || std::abs(actual - expected) > tol) {
        try {
            std::println(stderr,
                         "FAIL [line {}]: {} (actual={:.12g}, expected={:.12g}, tol={:.3g})",
                         loc.line(),
                         message,
                         actual,
                         expected,
                         tol);
        } catch (...) {
            std::abort();
        }
        std::abort();
    }
}

} // namespace wheel::test
