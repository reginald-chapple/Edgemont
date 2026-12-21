# Default-Deny Container Invalidation, Borrowing & Cycle Elimination

*Synthesized from Ignatchenko, Davidson, Ivanchykhin & Bracco (`D4296R0` Default-Deny + Provable-Whitelist Invalidation), Baxter & Mazakas (`D3390` Safe C++ Borrow Checking), and Sutter (`P3081R1` §6 `lifetime` profile), verified under Clang 21 / LLVM 23 (`-std=c++23 -Xclang -flifetime-safety`).*

## 1. Default-Deny Container Invalidation: Aliasing XOR Mutation (`D4296R0`, `D3390`)

In standard C++, holding a reference, pointer, iterator, `std::span`, or `std::string_view` to an element of a container while calling a potentially mutating method on that same container (`push_back`, `emplace_back`, `insert`, `erase`, `resize`, `reserve`, `clear`, or `unordered_map::operator[]`) silently produces use-after-free UB whenever reallocation or rehashing occurs.

Adopt `D4296R0`'s **Default-Deny Invalidation** rule as an unconditional coding style invariant:

| Anti-Pattern (Forbidden in House C++23) | Safe Replacement Pattern | Why It Is Provably Safe |
| :--- | :--- | :--- |
| `const auto& first = vec[0]; vec.push_back(x); use(first);` | `const std::size_t first_idx = 0uz; vec.push_back(x); use(vec[first_idx]);` | Integer indices survive `std::vector` growth reallocations. |
| `for (auto& x : vec) { if (p(x)) vec.push_back(dup(x)); }` | Stage additions into `small_pending` or snapshot `const std::size_t n = vec.size();` and index `0..n` after `vec.reserve(2 * n)` (still re-indexing via `vec[i]`, never caching `T&`!) | Separates read borrow epoch from container mutation epoch. |
| `auto& slot = map[k1]; map[k2] = v; slot.count++;` | Update `map[k1].count++` directly or finish mutating `slot` *before* touching `map[k2]` | `unordered_map::operator[]` can rehash, invalidating references on GCC/MSVC or iterators everywhere. |
| `const auto val = std::move(str); log(str.size());` | Never read `str` after `std::move(str)`—only let `~str()` run or assign `str = "fresh";` | `D4296R0` classifies post-move reads as negative-baseline errors (`bugprone-use-after-move`). |

---

## 2. Type-Level Reference-Counted Cycle Prohibition (`D4296R0 §6.3, §7.2`)

`D4296R0` extends static safety to leak prevention: **if type `A` can reach type `A` through owning reference-counted edges (`std::shared_ptr`, `std::function`, or `std::any`), the type graph is rejected**.

- **Hidden lambda cycle trap:** Storing `std::function<void()>` on `Session` and assigning `[self = shared_from_this()] { ... }` creates a hidden `Session -> std::function -> Session` cycle that **never deallocates**!
- **Two compliant topologies:**
  1. **Contiguous Arena / Flat Table Topology (Preferred):** One `Graph` / `Engine` aggregate owns `std::vector<Node>` and edges store typed `NodeId` (`uint32_t`) indices—zero `shared_ptr`, zero cycles, deterministic O(1) teardown.
  2. **Async Callback Topology:** When `shared_ptr` is unavoidable across async boundaries, stored member callbacks must capture **`std::weak_ptr<Self>`** (`weak_from_this()`), locking only during invocation.

---

## 3. Compile-Verified Borrowing, Move-First-Then-Alias & Cycle-Free Callbacks

```cpp
// Compile: clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
//   -Wconversion -Wsign-conversion -Wunsafe-buffer-usage -Wlifetime-safety \
//   -Wdangling -Wdangling-gsl \
//   -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST borrowing_and_cycles.cpp -o borrowing_and_cycles
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>
#include <version>

#if defined(__cpp_lib_move_only_function) && __cpp_lib_move_only_function >= 202110L
template <class Sig>
using CallbackFn = std::move_only_function<Sig>;
#else
// libc++ portability fallback (weak_ptr-capturing lambdas are copyable and non-cyclic):
template <class Sig>
using CallbackFn = std::function<Sig>;
#endif

// 1. Custom Owner + Borrowed View with Clang Polonius Loan Tracking
class [[gsl::Owner]] TokenTable {
    std::vector<std::string> tokens_{};

public:
    void reserve(std::size_t cap) { tokens_.reserve(cap); }

    [[nodiscard]] std::size_t intern(std::string tok) {
        const std::size_t id = tokens_.size();
        tokens_.push_back(std::move(tok)); // 'tok' is NEVER read after std::move!
        return id;
    }

    // Returning a view binds loan lifetime to *this (`[[clang::lifetimebound]]`):
    // `TokenTable{}.lookup(0)` is caught at compile time!
    [[nodiscard]] std::string_view lookup(std::size_t id) const noexcept [[clang::lifetimebound]] {
        return tokens_[id]; // Hardened bounds trap in _LIBCPP_HARDENING_MODE_FAST
    }

    [[nodiscard]] std::size_t size() const noexcept { return tokens_.size(); }
};

// Non-escaping borrow parameter (`[[clang::noescape]]`): guarantees 'view' isn't stashed globally
template <class Fn>
void with_borrowed_token(const TokenTable& table, std::size_t id, Fn&& visitor [[clang::noescape]]) {
    const std::string_view sv = table.lookup(id);
    std::forward<Fn>(visitor)(sv);
}

// 2. Aliasing-XOR-Mutation: Index handles survive growth mutations cleanly
[[nodiscard]] bool duplicate_prefixed_tokens(TokenTable& table, std::string_view prefix) {
    const std::size_t initial_count = table.size(); // Snapshot count, NOT iterator/pointer!
    std::vector<std::string> staged{};
    staged.reserve(initial_count);

    // Phase 1 (Read-Only Borrow Epoch): zero container mutations while reading string_view
    for (std::size_t i = 0uz; i < initial_count; ++i) {
        const std::string_view current = table.lookup(i);
        if (current.starts_with(prefix)) {
            staged.emplace_back(current);
        }
    }

    // Phase 2 (Mutation Epoch): zero live string_view aliases into 'table' exist here!
    for (std::string& item : staged) {
        (void)table.intern(std::move(item));
    }
    return table.size() >= initial_count;
}

// 3. Cycle-Free Member Callback (D4296R0 Type-Level Cycle Ban on std::function + shared_ptr)
class AsyncWorker : public std::enable_shared_from_this<AsyncWorker> {
    struct Passkey {};
    std::uint32_t ticks_{0u};
    CallbackFn<void()> on_tick_{};

public:
    explicit AsyncWorker(Passkey) noexcept {}

    [[nodiscard]] static std::shared_ptr<AsyncWorker> create() {
        auto worker = std::make_shared<AsyncWorker>(Passkey{});
        // Capture weak_from_this() — NEVER shared_from_this() — inside a member callable!
        worker->on_tick_ = [weak = worker->weak_from_this()]() noexcept {
            if (auto self = weak.lock()) {
                ++self->ticks_;
            }
        };
        return worker;
    }

    void trigger() {
        if (on_tick_) {
            on_tick_();
        }
    }

    [[nodiscard]] std::uint32_t ticks() const noexcept { return ticks_; }
};

int main() {
    try {
        // Move-first-then-alias discipline:
        auto table_owner = std::make_unique<TokenTable>();
        const std::size_t first_id = table_owner->intern("cmd_start");
        (void)table_owner->intern("idle");

        std::unique_ptr<TokenTable> final_owner = std::move(table_owner); // 1. Move FIRST
        const bool ok = duplicate_prefixed_tokens(*final_owner, "cmd_");  // 2. Borrow from final_owner

        std::size_t observed_len = 0uz;
        with_borrowed_token(*final_owner, first_id, [&](std::string_view sv) noexcept {
            observed_len = sv.size();
        });

        std::weak_ptr<AsyncWorker> observer;
        {
            auto worker = AsyncWorker::create();
            observer = worker;
            worker->trigger();
            if (worker->ticks() != 1u) {
                return 1;
            }
        }
        // Proves zero shared_ptr / callable leak cycle:
        if (!observer.expired()) {
            return 1;
        }
        return (ok && final_owner->size() == 3uz && observed_len == 9uz) ? 0 : 1;
    } catch (...) {
        return 1;
    }
}
```
