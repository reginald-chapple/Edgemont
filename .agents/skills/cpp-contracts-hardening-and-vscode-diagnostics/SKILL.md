---
name: cpp-contracts-hardening-and-vscode-diagnostics
description: >-
  Enforces C++20/23 contract failure-response policy, standard library hardening,
  and live VS Code Problems-pane safety diagnostics synthesized from WG21 P3471R4
  (Standard Library Hardening), P3589R3 (Profiles Invariance), P4306R1/P4308R1/P4318R1
  (Implicit Contract Assertions & Runtime Checking Configuration), and the OpenSSF
  Compiler Hardening Guide (2026): fail-fast trap preconditions vs. std::expected
  operational errors, ban on observe (log-and-continue) and throwing UB handlers,
  side-effect-free assertions, and drop-in VS Code .clangd, .clang-tidy,
  CMakePresets.json, and .vscode templates via bootstrap_vscode_cpp.sh. Use when
  writing assertions/preconditions, configuring C++ build hardening, or setting up
  VS Code C++ live safety diagnostics.
---

# C++23 Contract Failure Policy, Stdlib Hardening & VS Code Live Diagnostics

Runtime failure-response discipline, standard-library precondition hardening, and sub-second VS Code editor enforcement distilled from **WG21 `P3471R4`** (*Varlamov & Dionne*), **`P3589R3`** (*Dos Reis*), **`P4306R1` / `P4308R1` / `P4318R1`** (*Falco, Voutilainen, Gill*), and the **OpenSSF *Compiler Options Hardening Guide* (2026)**.

> **Scope Distinction:** Use **`cpp-contracts-hardening-and-vscode-diagnostics`** for assertion/precondition trap semantics, `P3471R4` stdlib hardening modes, and bootstrapping VS Code live `clangd`/`clang-tidy`/CMake diagnostics. Use **`cpp-error-handling-and-contracts`** for `std::expected`/`std::error_code`/Abrahams exception-safety design, **`cpp-safe-coding-profiles`** for the 5 C++23 authoring profiles, **`cpp-secure-coding-and-hardening`** for binary linker mitigations, crypto, fuzzing, and SBOMs, and **`cpp-verification-and-static-analysis`** for 6-layer CI gating.

## High-Priority Rules

### 1. Fail-Fast Trap Policy — Never `observe` or Throw on Invariant/UB Checks (`P4306R1`, `P4308R1`, `P4318R1`)
- **Programmer bugs must trap immediately:** Violated preconditions, internal invariants, and out-of-bounds indices indicate corrupted program state—terminate immediately via `__builtin_trap()` / `std::abort()`.
- **Ban `observe` (log-and-continue) on UB-guarding checks (`P4318R1`):** Continuing execution after an invariant/bounds failure runs on undefined state, turning a deterministic crash into an exploitable memory-corruption continuation.
- **Ban throwing violation handlers on preconditions/UB (`P4308R1`):** Throwing from implicit or low-level assertions collides with `noexcept` move constructors, destructors, and `noexcept(...)` traits. Use `std::expected<T, E>` (or domain exceptions in constructors) **strictly for operational/input errors**, never programmer bugs.

### 2. Side-Effect-Free Subset-of-Superset Invariance (`P3589R3`, `P4222R3`)
- **Pure predicates only:** Never mutate state, advance iterators, or perform I/O inside an assertion check. A valid, bug-free program must exhibit **identical observable behavior** across `debug-strict`, `asan-ubsan-hardened`, and `release-openssf-hardened` builds.

### 3. Mandatory Standard Library Hardening (`P3471R4`)
- Turn stdlib UB (`span::operator[]`, `vector::operator[]`, `optional::operator*`, `expected::operator*`) into deterministic traps across all builds:
  - **Clang `libc++`:** `-D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST` in release (~0.3% overhead); `_LIBCPP_HARDENING_MODE_DEBUG` in test/sanitizer presets.
  - **GCC `libstdc++`:** `-D_GLIBCXX_ASSERTIONS` in release; `-D_GLIBCXX_DEBUG` in isolated test presets.
  - **MSVC STL:** `/sdl /GS /guard:cf` (plus `_MSVC_STL_DESTRUCTOR_TOMBSTONES=1` in debug/audit builds).

### 4. Sub-Second VS Code Problems-Pane Enforcement (`clangd` + `clang-tidy` + CMake Presets)
- Install the drop-in templates (`.clangd`, `.clang-tidy`, `CMakePresets.json`, `.vscode/settings.json`, `.vscode/tasks.json`) so VS Code surfaces `-Wunsafe-buffer-usage`, `-Xclang -flifetime-safety`, `bugprone-use-after-move`, and `-Wconversion` in **< 1 second** on every edit; disable `C_Cpp.intelliSenseEngine` so `clangd` owns diagnostics cleanly.

## VS Code Project Bootstrapper & Verification

```sh
# Bootstrap a VS Code C++23 project with live safety-profile diagnostics & hardened CMake presets
./skills/cpp-contracts-hardening-and-vscode-diagnostics/scripts/bootstrap_vscode_cpp.sh --dry-run /path/to/cpp-project
./skills/cpp-contracts-hardening-and-vscode-diagnostics/scripts/bootstrap_vscode_cpp.sh --with-agents-rules /path/to/cpp-project

# Validate bundled .clang-tidy configuration cleanly
clang-tidy --config-file=./skills/cpp-contracts-hardening-and-vscode-diagnostics/resources/.clang-tidy --verify-config
```

## References & Drop-In Templates
- [Contract Trap Policy, `noexcept` Hazards & `P3471R4` Stdlib Hardening](./references/contracts-trap-policy-and-stdlib-hardening.md) — Failure-response comparison grid, side-effect-free `safe_expect` / `consteval` trap helpers, and cross-vendor stdlib hardening table.
- [VS Code Live Diagnostics Mapping & `NOLINT` Governance](./references/vscode-live-diagnostics-and-presets.md) — Profile-to-`clangd`/`clang-tidy`/`CMakePresets` mapping table, VS Code `clangd` setup, and suppression audit rules.
- **Templates:** [`.clangd`](./resources/.clangd) | [`.clang-tidy`](./resources/.clang-tidy) | [`CMakePresets.json`](./resources/CMakePresets.json) | [`vscode-settings.json`](./resources/vscode-settings.json) | [`vscode-tasks.json`](./resources/vscode-tasks.json) | [`bootstrap_vscode_cpp.sh`](./scripts/bootstrap_vscode_cpp.sh)
