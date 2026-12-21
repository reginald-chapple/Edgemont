# `init`, `type` & `arithmetic` Safety Profiles in Valid ISO C++23

*Synthesized from Bjarne Stroustrup (`P4222R3` Initialization Profile), Herb Sutter (`P3081R1` Core Safety Profiles), Gabriel Dos Reis (`P3589R3` Profiles Framework), and Sean Baxter / Christian Mazakas (`D3390` Safe C++), verified under Clang 21 / LLVM 23 (`-std=c++23`).*

## 1. Translating Draft WG21 Profile Concepts into Shipping ISO C++23

Agents must enforce the **semantic invariants** of WG21 safety papers without emitting uncompilable draft attributes:

| Profile & Paper Source | Unstandardized Draft Syntax (**NEVER Emit**) | Valid ISO C++23 Idiom (**ALWAYS Emit**) | Shipping Compiler / Analyzer Enforcement |
| :--- | :--- | :--- | :--- |
| **`init` — Single Init** (`P4222R3`) | `int x;` then multi-branch writes; `now_init(x)` | `const auto x = [&]() -> int { ... }();` (IILE) | `-Wall -Wuninitialized` + `clang-tidy` `cppcoreguidelines-init-variables` |
| **`init` — Static Init** (`P4222R3`) | Implicit runtime dynamic static initialization | `constinit` on mutable statics; `inline constexpr` on constants | Compiler `constinit` error + ASan `check_initialization_order=1` |
| **`init` — Raw Storage** (`P4222R3`) | `[[uninit]] T buf;`, `[[ref_to_uninit]]`, `[[must_init]]` | `alignas(T) std::array<std::byte, sizeof(T)>` + `std::construct_at` / `std::destroy_at` | `-ftrivial-auto-var-init=zero` + `--analyze` `UninitializedObject:Pedantic=true` |
| **`type` — Casts** (`P3081R1 §4`) | `[[profiles::suppress(std::type)]]` on C-casts / `const_cast` | `static_cast` (safe), `std::bit_cast` (value punning); ban `const_cast` & C-casts | `-Wold-style-cast -Wcast-qual` + `cppcoreguidelines-pro-type-*` |
| **`type` — Unions** (`P3081R1` / `D3390`) | Naked `union` or `choice` keyword | `std::variant<Ts...>` + exhaustive `std::visit(Overloaded{...}, v)` | `cppcoreguidelines-pro-type-union-access` |
| **`arithmetic`** (`P3081R1 §7`) | `[[profiles::suppress(std::arithmetic)]]` | `std::cmp_less`, `std::in_range`, checked `narrow<To>(v)`, pre-mul overflow guard | `-Wconversion -Wsign-conversion` + `-fsanitize=undefined,implicit-integer-truncation` |

---

## 2. `init` Profile: IILE, `constinit` & Single-Lifecycle Raw Storage (`P4222R3`)

Stroustrup's initialization profile establishes three core invariants:
1. Every object is initialized **before** it is read (except raw `std::byte` / `unsigned char` storage).
2. Every object is initialized **at most once** and destroyed **at most once** before its storage is reused.
3. Every static-duration object is **compile-time initialized** (`constexpr` or `constinit`).

When deferred construction is legitimately required (e.g., fixed-capacity slots or custom arenas without `std::optional`'s copy requirements), encapsulate `std::byte` storage inside an RAII wrapper that makes double-init, uninitialized reads, and leaked destruction impossible:

```cpp
// Compile: clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
//   -Wold-style-cast -Wconversion -Wsign-conversion -Wunsafe-buffer-usage \
//   -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST init_type_arith.cpp -o init_type_arith
#include <array>
#include <bit>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <limits>
#include <memory>
#include <new>
#include <optional>
#include <string>
#include <utility>
#include <variant>

// 1. P4222R3 Static Rule: Static-duration state MUST be compile-time initialized (constinit / constexpr).
class BootSequence {
    static constinit inline std::uint64_t epoch_{1u}; // Encapsulated constinit static (no SIOF!)
public:
    [[nodiscard]] static std::uint64_t current() noexcept { return epoch_; }
};

// Fail-fast side-effect-free precondition trap (never log-and-continue on invariant violation).
constexpr void safe_precondition(bool ok) noexcept {
    if (!ok) {
        if consteval {
            std::abort(); // Triggers hard compile error if evaluated in constexpr!
        } else {
            __builtin_trap();
        }
    }
}

// 2. P4222R3 Raw-Storage Rule: Encapsulate std::byte storage so objects are constructed once
//    and destroyed once before memory reuse.
template <class T>
class DeferredSlot {
    alignas(T) std::array<std::byte, sizeof(T)> storage_{}; // Only std::byte may pre-exist T
    bool engaged_{false};

#pragma clang unsafe_buffer_usage begin
    [[nodiscard]] T* raw_unlaundered() noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) -- P4222R3 aligned std::byte slot storage for T
        return reinterpret_cast<T*>(storage_.data());
    }
    [[nodiscard]] T* ptr() noexcept {
        return std::launder(raw_unlaundered());
    }
    [[nodiscard]] const T* ptr() const noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) -- P4222R3 aligned std::byte slot storage for const T
        return std::launder(reinterpret_cast<const T*>(storage_.data()));
    }
#pragma clang unsafe_buffer_usage end

public:
    DeferredSlot() = default;
    DeferredSlot(const DeferredSlot&) = delete;
    DeferredSlot& operator=(const DeferredSlot&) = delete;
    DeferredSlot(DeferredSlot&&) = delete;
    DeferredSlot& operator=(DeferredSlot&&) = delete;

    ~DeferredSlot() noexcept { reset(); }

    template <class... Args>
        requires std::constructible_from<T, Args...>
    T& emplace_once(Args&&... args) {
        safe_precondition(!engaged_); // P4222R3: An object can be initialized only once
        T* constructed = std::construct_at(raw_unlaundered(), std::forward<Args>(args)...);
        engaged_ = true;
        return *constructed;
    }

    void reset() noexcept {
        if (engaged_) {
            std::destroy_at(ptr()); // P4222R3: Destroyed once before memory reuse
            engaged_ = false;
        }
    }

    [[nodiscard]] bool has_value() const noexcept { return engaged_; }

    [[nodiscard]] T& value() & noexcept [[clang::lifetimebound]] {
        safe_precondition(engaged_);
        return *ptr();
    }
    [[nodiscard]] const T& value() const& noexcept [[clang::lifetimebound]] {
        safe_precondition(engaged_);
        return *ptr();
    }
};
```

---

## 3. `type` & `arithmetic` Profiles: Exhaustive Choice Types & Checked Math (`P3081R1`, `D3390`)

- **Exhaustive `Overloaded` visitation (`D3390` choice types):** Never store tagged unions manually; `std::variant` + `Overloaded` turns a missing case into a compile-time failure, and `std::bit_cast` replaces undefined type-punning casts.
- **Mixed-sign & narrowing discipline (`P3081R1 §7`):** In `i < vec.size()`, signed `int i = -1` converts to `SIZE_MAX` and evaluates `false`! Always compare mixed signedness with `std::cmp_less(i, vec.size())` and check narrowing before `static_cast`.

```cpp
// Continuation of init_type_arith.cpp
template <class... Ts>
struct Overloaded : Ts... {
    using Ts::operator()...;
};

struct IdleState {};
struct RunningState { std::uint32_t active_workers{0}; };
struct FaultState { std::int32_t error_code{0}; };
using EngineState = std::variant<IdleState, RunningState, FaultState>;

// Note: std::visit can throw std::bad_variant_access on valueless_by_exception, so omit outer noexcept (E.12):
[[nodiscard]] constexpr std::uint32_t active_worker_count(const EngineState& st) {
    return std::visit(Overloaded{
        [](IdleState) noexcept -> std::uint32_t { return 0u; },
        [](RunningState r) noexcept -> std::uint32_t { return r.active_workers; },
        [](FaultState) noexcept -> std::uint32_t { return 0u; },
    }, st);
}

// P3081R1 Arithmetic Profile: Trap-on-violation integer narrowing
template <std::integral To, std::integral From>
[[nodiscard]] constexpr To narrow_fast(From v) noexcept {
    safe_precondition(std::in_range<To>(v));
    return static_cast<To>(v);
}

// Overflow-safe byte-allocation size calculator: checks BEFORE multiplication
template <class T>
[[nodiscard]] constexpr std::optional<std::size_t>
checked_alloc_bytes(std::size_t count, std::size_t header_bytes = 0uz) noexcept {
    constexpr std::size_t max_sz = std::numeric_limits<std::size_t>::max();
    if (header_bytes > max_sz) {
        return std::nullopt;
    }
    if (count > (max_sz - header_bytes) / sizeof(T)) {
        return std::nullopt;
    }
    return header_bytes + (count * sizeof(T));
}

int main() {
    try {
        // IILE multi-branch const initialization (P4222R3 + Core Guidelines ES.28):
        const int requested_idx = 2;
        const EngineState state = [&]() -> EngineState {
            if (requested_idx == 0) return IdleState{};
            if (requested_idx > 0)  return RunningState{narrow_fast<std::uint32_t>(requested_idx)};
            return FaultState{-1};
        }();

        // Safe mixed-sign comparison (std::cmp_less handles negative signed ints without wrap):
        const int cursor = -1;
        const std::size_t bound = 4uz;
        safe_precondition(std::cmp_less(cursor, bound) && BootSequence::current() == 1u);

        // Safe bit representation inspection (no reinterpret_cast UB):
        const float sample = 1.0f;
        const auto bits = std::bit_cast<std::uint32_t>(sample);
        safe_precondition(bits == 0x3f800000u);

        // Overflow check catches SIZE_MAX wrap before allocation:
        safe_precondition(!checked_alloc_bytes<std::uint64_t>(std::numeric_limits<std::size_t>::max() / 2uz).has_value());
        safe_precondition(checked_alloc_bytes<std::uint64_t>(8uz, 16uz) == 80uz);

        DeferredSlot<std::string> slot;
        slot.emplace_once("profile-clean");
        safe_precondition(slot.value() == "profile-clean");
        slot.reset();
        slot.emplace_once("reused-after-destroy");

        return (active_worker_count(state) == 2u && slot.value().size() == 20uz) ? 0 : 1;
    } catch (...) {
        return 1;
    }
}
```
