---
name: cpp-safe-coding-profiles
description: >-
  Enforces WG21 C++ Safety Profiles and borrow/invalidation discipline as a
  compile-verified ISO C++23 coding dialect synthesized from P3081R1 (Core
  Safety Profiles), P3589R3/P3970R0 (Profiles Framework), P4222R3
  (Initialization Profile), D4296R0 (Default-Deny Invalidation), and D3390
  (Safe C++): single-init IILE/constinit/construct_at discipline, ban on
  const_cast/C-casts/unions/unquarantined reinterpret_cast, -Wunsafe-buffer-usage
  spatial bounds quarantine and zstring_view C-string safety, aliasing-XOR-mutation
  container invalidation rules, post-move read ban, type-level shared_ptr/function
  cycle ban, and checked integer/narrowing math—without emitting uncompilable
  draft C++26/Circle syntax. Use whenever writing, refactoring, or reviewing C++
  to adhere to strict safety-profile coding standards.
---

# C++23 Safe Coding Dialect & Enforced Safety Profiles

Prescriptive subset-of-superset C++23 authoring rules translating **WG21 Safety Profiles (`P3081R1`, `P3589R3`, `P3970R0`)**, **Stroustrup's Initialization Profile (`P4222R3`)**, **Default-Deny Container Invalidation (`D4296R0`)**, and **Borrow / Choice-Type Discipline (`D3390`)** into valid ISO C++23 enforced today by Clang/GCC/MSVC and `clang-tidy`.

> **Scope Distinction:** Use **`cpp-safe-coding-profiles`** as the primary authoring style guide for enforcing `init`, `type`, `bounds` (`zstring_view` & `unsafe_buffer_usage` quarantines), `lifetime`/`invalidation`, and `arithmetic` rules in C++23 code. Pair with **`cpp-memory-allocation-playbook`** for storage/allocator tier selection, **`cpp-contracts-hardening-and-vscode-diagnostics`** for fail-fast trap macros, stdlib hardening, and VS Code `.clangd`/`.clang-tidy` live diagnostics, and **`cpp-verification-and-static-analysis`** for full 6-layer CI proofs.

## Mandatory Profile Rules (Valid ISO C++23 Only)

> **Syntax Guardrail:** Never emit unstandardized draft attributes or keywords (`[[profiles::suppress(...)]]`, `[[uninit]]`, `[[ref_to_uninit]]`, `[[may_invalidate]]`, Circle `safe` / `^`, or C++26 `pre`/`post`) in `-std=c++23` targets. Express every rule below in standard C++23.

### 1. `init` Profile — Initialize Once Before Read, Destroy Once Before Reuse (`P4222R3`)
- **Single initialization at definition:** Declare locals at first use and mark them `const` by default; express multi-branch `const` setup with an immediately-invoked lambda (`const auto cfg = [&]{ ... }();`).
- **Compile-time static init & raw storage:** Annotate mutable non-local statics/thread-locals `constinit`. Wrap deferred/arena raw storage in `std::byte` buffers managed strictly via `std::construct_at` and `std::destroy_at`—never overwrite uninitialized non-trivial memory or reuse storage before destruction.

### 2. `type` & `arithmetic` Profiles — Cast Hygiene, Choice Types & Checked Math (`P3081R1`, `D3390`)
- **Type safety:** Ban C-style casts (`-Wold-style-cast`), `const_cast` (casting away `const`), `va_list`, and naked `union` (replace with `std::variant` + exhaustive `Overloaded` visitation). Use `std::bit_cast<To>(from)` for value-representation punning; restrict `reinterpret_cast` strictly to `std::byte` / `std::uintptr_t` inside audited FFI/arena helpers.
- **Arithmetic safety:** Require clean `-Wconversion -Wsign-conversion` builds. Compare mixed signed/unsigned integers via `std::cmp_less` / `std::in_range`, narrow via checked `narrow<To>(from)`, and validate `count <= (SIZE_MAX - hdr) / sizeof(T)` *before* multiplying buffer sizes.

### 3. `bounds` Profile — Zero Raw Pointer Math, Quarantine & `zstring_view` (`P3081R1 §5, §8`)
- **Continuous bounds tracking:** Ban raw `p + i`, `++p`, `p[i]`, and ad-hoc 2-arg `std::span(ptr, len)` in domain code (`-Wunsafe-buffer-usage`). Derive slices from owning containers via `std::span{owner}.first(n)` / `.subspan(off, n)` under `_LIBCPP_HARDENING_MODE_FAST` / `_GLIBCXX_ASSERTIONS`.
- **Null-terminated C boundaries:** Never pass `std::string_view::data()` to C `const char*` APIs; accept a `zstring_view` wrapper (disallow implicit construction from `std::string_view`).
- **Granular quarantine (`P3081` opt-out analog):** Confine unavoidable FFI, custom-arena, or aligned-SIMD pointer adoption to single-purpose helpers bracketed by `#pragma clang unsafe_buffer_usage begin` / `end` with an inline bounds proof.

### 4. `lifetime` & `invalidation` Profile — Aliasing XOR Mutation (`D4296R0`, `D3390`)
- **Default-deny invalidation:** Never hold an iterator, reference, pointer, `std::span`, or `std::string_view` into a container across *any* potentially mutating call on that container (`push_back`, `insert`, `erase`, `resize`, `reserve`, `clear`, `map[k]`). Store integer indices or finish reads before mutating.
- **Zero post-move reads & cycle ban:** After `std::move(x)`, only destroy or reassign `x` (`bugprone-use-after-move`); always **move-first-then-alias**. Ban type-level `shared_ptr` / `std::function` / `std::any` ownership cycles (`D4296R0`), and annotate borrows with `[[clang::lifetimebound]]` / `[[clang::noescape]]`.

## Verification Commands

```sh
# Enforce all 5 profiles at compile time (LLVM Clang 22/23+; on Apple Clang 21 add: -Xclang -flifetime-safety)
clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
  -Wold-style-cast -Wconversion -Wsign-conversion -Wshadow \
  -Wunsafe-buffer-usage -Wlifetime-safety -Wdangling -Wdangling-gsl \
  -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST -fsyntax-only target.cpp
```

## References
- [`init`, `type` & `arithmetic` Profiles in ISO C++23](./references/init-type-and-arithmetic-profiles.md) — WG21-to-C++23 translation table, IILE/`constinit`/`DeferredSlot<T>`, exhaustive `std::variant`, and checked narrowing/overflow helpers.
- [`bounds` Quarantine Helpers, `mdspan` Row Slicing & `zstring_view`](./references/bounds-quarantine-and-zstring-view.md) — `#pragma clang unsafe_buffer_usage` FFI/arena/SIMD wrappers clean under `-Wunsafe-buffer-usage` and standalone `zstring_view`.
- [Default-Deny Container Invalidation, Borrowing & Cycle Elimination](./references/default-deny-invalidation-and-borrowing.md) — `D4296R0`/`D3390` aliasing-XOR-mutation patterns, post-move ban, `[[clang::lifetimebound]]`, and type-level cycle breaking.
