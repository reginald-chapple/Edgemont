# Contract Trap Policy, `noexcept` Hazards & `P3471R4` Stdlib Hardening

*Synthesized from Konstantin Varlamov & Louis Dionne (`P3471R4` Standard Library Hardening), Vinnie Falco & Ville Voutilainen (`P4306R1` Configuring Runtime Checking; `P4308R1` Eight Responses to a Throwing Implicit Contract Assertion), Vinnie Falco & Mungo Gill (`P4318R1` Transient Benefit, Perpetual Cost), and Gabriel Dos Reis (`P3589R3` C++ Profiles Framework), verified under Clang 21 / LLVM 23 (`-std=c++23`).*

## 1. Failure-Response Evaluation Matrix (`P4306R1`, `P4308R1`, `P4318R1`)

When a runtime check guards an internal invariant, narrow precondition, or core-language/stdlib undefined behavior, agents must choose the failure response from deployed engineering evidence:

| Response Strategy | House Policy | `noexcept` & Move Safe? | Prevents Corrupt Continuation? | Engineering Rationale (`P4306R1` / `P4308R1` / `P4318R1`) |
| :--- | :---: | :---: | :---: | :--- |
| **Fast Hardware Trap** (`__builtin_trap()` / `__fastfail`) | **REQUIRED (Release & Hot Paths)** | **Yes** | **Yes** | Single instruction (`brk`/`ud2`), zero binary bloat, uncatchable, deployed at scale in `libc++` `_FAST` (~0.3% overhead). |
| **Diagnostic + `std::abort()`** | **ALLOWED (Debug / Test Builds)** | **Yes** | **Yes** | Emits `source_location` + expression to `stderr` before immediate termination (`_LIBCPP_HARDENING_MODE_DEBUG`). |
| **Throwing Violation Handler** (`throw ContractError{}`) | **FORBIDDEN** | **No** (`P4308R1`) | Partial | Breaks `noexcept` operator invariants, triggers unexpected `std::terminate` inside `noexcept` moves/destructors, and has zero production deployment record on core UB. |
| **Log-and-Continue (`observe`)** | **FORBIDDEN** | Yes | **NO (`P4318R1`)** | Execution proceeds on undefined/corrupted program state; carries perpetual codegen/security risk for at most a one-time legacy rollout benefit. |

### Separating Bug Traps from Operational Error Channels
- **Bug (Broken Contract):** Caller passes `lo > hi` to `clamp_range(val, lo, hi)` or indexes past `span.size()` -> **Trap (`safe_expect(lo <= hi)`)**.
- **Operational Failure (Untrusted Input / Environment):** External JSON config has `"min": 50, "max": 10` or socket disconnects -> **Return `std::expected<RangeConfig, ConfigError>`** *before* constructing the domain type! Once validated into a domain type (`ValidatedRange`), downstream kernels rely on its class invariant without redundant branching.

---

## 2. Portable Standard Library Hardening Matrix (`P3471R4`)

`P3471R4` standardizes turning library precondition violations (`span[]`, `mdspan[]`, `vector[]`, `string[]`, `optional::operator*`, `expected::operator*`) from silent UB into deterministic contract traps without breaking ABI:

| Toolchain / Standard Library | Production Release Flag (ABI-Stable) | Debug / CI Audit Flag | Key Preconditions Enforced |
| :--- | :--- | :--- | :--- |
| **LLVM / Apple Clang (`libc++` 18+)** | `-D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST` | `-D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_DEBUG` *(or `_EXTENSIVE`)* | `span`/`vector`/`array`/`mdspan` bounds, `optional`/`expected` engaged access, non-empty `front()`/`back()`/`pop_back()` |
| **GCC (`libstdc++`)** | `-D_GLIBCXX_ASSERTIONS` | `-D_GLIBCXX_DEBUG` *(Note: changes container ABI—test builds only!)* | Bounds checks, null smart-pointer deref, `_DEBUG` iterator invalidation/ownership tracking |
| **MSVC (`Microsoft STL` `v180`)** | `/sdl /GS /guard:cf` | `/D_ITERATOR_DEBUG_LEVEL=2 /D_MSVC_STL_DESTRUCTOR_TOMBSTONES=1` | Checked iterators, bounds traps, destroyed-object pointer poisoning |

---

## 3. Compile-Verified Side-Effect-Free Preconditions & Validated Domain Types

To uphold **`P3589R3` Subset-of-Superset Invariance**, contract checks must never mutate state:
1. Evaluate predicates inside a `const`-context helper or accept `bool` computed exclusively from `const` observers.
2. Make checks `constexpr`-aware via C++23 `if consteval`: any contract failure during constant evaluation becomes a **compile-time error**, while runtime failures execute `__builtin_trap()`.

```cpp
// Compile: clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
//   -Wconversion -Wsign-conversion -Wunsafe-buffer-usage \
//   -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST contracts_and_hardening.cpp -o contracts_and_hardening
#include <array>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <expected>
#include <span>

// 1. Fail-Fast Trap Contract Primitive:
//    - In consteval/constexpr: calling non-constexpr std::abort() forces a hard compile error!
//    - At runtime: __builtin_trap() halts immediately without unwinding through noexcept frames.
constexpr void safe_expect(bool condition) noexcept {
    if (!condition) [[unlikely]] {
        if consteval {
            std::abort();
        } else {
            __builtin_trap();
        }
    }
}

// Pure-Predicate Overload: accepts a zero-arg callable invoked as const to discourage state mutation
template <class Pred>
    requires std::invocable<const Pred&> && std::convertible_to<std::invoke_result_t<const Pred&>, bool>
constexpr void safe_expect_pure(const Pred& pred) noexcept {
    safe_expect(static_cast<bool>(pred()));
}

// 2. Boundary Parse vs. Domain Invariant Pattern ("Parse, Don't Validate")
enum class ConfigError : std::uint8_t {
    EmptyInput,
    InvertedBounds,
    OutOfHardwareRange,
};

class QuantizerWindow {
    std::int32_t low_{0};
    std::int32_t high_{0};

    constexpr QuantizerWindow(std::int32_t lo, std::int32_t hi) noexcept
        : low_{lo}, high_{hi} {
        // Internal invariant proof—never throws, never logs-and-continues:
        safe_expect(low_ <= high_);
    }

public:
    // Operational boundary: untrusted external inputs return std::expected, NEVER trap!
    [[nodiscard]] static constexpr std::expected<QuantizerWindow, ConfigError>
    from_untrusted(std::int32_t lo, std::int32_t hi) noexcept {
        if (lo > hi) {
            return std::unexpected{ConfigError::InvertedBounds};
        }
        if (lo < -32768 || hi > 32767) {
            return std::unexpected{ConfigError::OutOfHardwareRange};
        }
        return QuantizerWindow{lo, hi};
    }

    [[nodiscard]] constexpr std::int32_t clamp(std::int32_t sample) const noexcept {
        safe_expect_pure([&]() noexcept { return low_ <= high_; });
        if (sample < low_) return low_;
        if (sample > high_) return high_;
        return sample;
    }
};

// Compile-time proof via constexpr oracle: valid window succeeds at compile time!
consteval bool verify_constexpr_contracts() {
    const auto win = QuantizerWindow::from_untrusted(-100, 100);
    if (!win.has_value()) return false;
    const auto bad = QuantizerWindow::from_untrusted(50, 10);
    return !bad.has_value() && bad.error() == ConfigError::InvertedBounds && win->clamp(250) == 100;
}
static_assert(verify_constexpr_contracts());

int main() {
    const auto win = QuantizerWindow::from_untrusted(-10, 10);
    if (!win.has_value()) {
        return 1;
    }
    const std::array<std::int32_t, 3> values_arr{-25, 4, 19};
    const std::span<const std::int32_t> samples{values_arr};
    // Under _LIBCPP_HARDENING_MODE_FAST, samples[i] is hardware-trap bounds-checked:
    const std::int32_t total = win->clamp(samples[0]) + win->clamp(samples[1]) + win->clamp(samples[2]);
    return total == 4 ? 0 : 1;
}
```
