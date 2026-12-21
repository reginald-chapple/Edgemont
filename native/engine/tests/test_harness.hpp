/// @file test_harness.hpp
/// @brief Zero-global-state C++23 test assertion helpers, RAII zero-heap allocation
/// trap, and L2 oracle JSON fixture loader for `gravity_planner` verification suites.
#pragma once

#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <new>
#include <optional>
#include <print>
#include <source_location>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace gravity::test {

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

/// @brief Encapsulates `constinit` atomic state for global `operator new` traps
/// verifying zero dynamic heap allocations across hot-path planning kernels.
class HeapTrap {
public:
    [[nodiscard]] static std::atomic<bool>& armed_flag() noexcept {
        static constinit std::atomic<bool> flag{false};
        return flag;
    }

    [[nodiscard]] static std::atomic<std::uint64_t>& alloc_counter() noexcept {
        static constinit std::atomic<std::uint64_t> counter{0ULL};
        return counter;
    }

    static void arm() noexcept {
        armed_flag().store(true, std::memory_order_release);
    }

    static void disarm() noexcept {
        armed_flag().store(false, std::memory_order_release);
    }

    static void reset_and_arm() noexcept {
        alloc_counter().store(0ULL, std::memory_order_relaxed);
        arm();
    }

    [[nodiscard]] static std::uint64_t count() noexcept {
        return alloc_counter().load(std::memory_order_relaxed);
    }

    [[nodiscard]] static void* allocate_or_trap(std::size_t size) {
        if (armed_flag().load(std::memory_order_acquire)) {
            alloc_counter().fetch_add(1ULL, std::memory_order_relaxed);
            try {
                std::println(stderr,
                             "[FATAL] Unexpected heap allocation of {} bytes inside zero-alloc hot path",
                             size);
            } catch (...) {
                std::abort();
            }
            std::abort();
        }
        // NOLINTNEXTLINE(cppcoreguidelines-no-malloc,cppcoreguidelines-owning-memory) -- global operator new test trap delegates directly to malloc to avoid recursion
        void* const ptr = std::malloc(size == 0uz ? 1uz : size);
        if (ptr == nullptr) {
            throw std::bad_alloc();
        }
        return ptr;
    }

    static void deallocate(void* ptr) noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-no-malloc,cppcoreguidelines-owning-memory) -- global operator delete test trap pairs with malloc in allocate_or_trap
        std::free(ptr);
    }
};

/// @brief Non-movable RAII guard forbidding heap allocations within its lexical scope.
class ScopedNoHeapAllocations {
public:
    ScopedNoHeapAllocations() noexcept {
        HeapTrap::reset_and_arm();
    }

    ~ScopedNoHeapAllocations() noexcept {
        HeapTrap::disarm();
    }

    ScopedNoHeapAllocations(const ScopedNoHeapAllocations&) = delete;
    ScopedNoHeapAllocations& operator=(const ScopedNoHeapAllocations&) = delete;
    ScopedNoHeapAllocations(ScopedNoHeapAllocations&&) = delete;
    ScopedNoHeapAllocations& operator=(ScopedNoHeapAllocations&&) = delete;
};

/// @brief Loads a golden L2 oracle fixture JSON file from `GRAVITY_PROOFS_FIXTURES_DIR`,
/// `src/proofs/fixtures`, or `../proofs/fixtures`.
[[nodiscard]] inline std::optional<std::string> try_read_fixture(std::string_view filename) {
#if defined(GRAVITY_PROOFS_FIXTURES_DIR)
    constexpr std::array<std::string_view, 3> roots{
        GRAVITY_PROOFS_FIXTURES_DIR,
        "src/proofs/fixtures",
        "../proofs/fixtures",
    };
#else
    constexpr std::array<std::string_view, 2> roots{
        "src/proofs/fixtures",
        "../proofs/fixtures",
    };
#endif
    for (const std::string_view root : roots) {
        std::string path{root};
        path.push_back('/');
        path.append(filename);
        std::ifstream ifs{path};
        if (ifs.good()) {
            std::ostringstream ss;
            ss << ifs.rdbuf();
            return ss.str();
        }
    }
    std::println("[SKIP] external fixture not present: {}", filename);
    return std::nullopt;
}

/// @brief Extracts a flat JSON array of `double` values following `"key": [`.
[[nodiscard]] inline std::vector<double> json_array(const std::string& json, std::string_view key) {
    std::string quoted{"\""};
    quoted.append(key);
    quoted.push_back('"');

    const std::size_t kpos = json.find(quoted);
    expect(kpos != std::string::npos, "JSON key found");
    const std::size_t lb = json.find('[', kpos);
    const std::size_t rb = json.find(']', lb);
    expect(lb != std::string::npos && rb != std::string::npos, "JSON array brackets found");

    std::vector<double> vals;
    const std::string body = json.substr(lb + 1uz, rb - lb - 1uz);
    std::size_t idx = 0uz;
    while (idx < body.size()) {
        while (idx < body.size() &&
               (body[idx] == ' ' || body[idx] == ',' || body[idx] == '\n' ||
                body[idx] == '\r' || body[idx] == '\t')) {
            ++idx;
        }
        if (idx >= body.size()) {
            break;
        }
        std::size_t consumed = 0uz;
        vals.push_back(std::stod(body.substr(idx), &consumed));
        idx += consumed;
    }
    return vals;
}

/// @brief Extracts a numeric JSON field value following `"key":` starting at `start`.
[[nodiscard]] inline double json_number(const std::string& json,
                                        std::string_view key,
                                        std::size_t start = 0uz) {
    std::string quoted{"\""};
    quoted.append(key);
    quoted.push_back('"');

    const std::size_t kpos = json.find(quoted, start);
    expect(kpos != std::string::npos, "JSON numeric key found");
    const std::size_t colon = json.find(':', kpos);
    expect(colon != std::string::npos, "JSON colon found");
    return std::stod(json.substr(colon + 1uz));
}

}  // namespace gravity::test
