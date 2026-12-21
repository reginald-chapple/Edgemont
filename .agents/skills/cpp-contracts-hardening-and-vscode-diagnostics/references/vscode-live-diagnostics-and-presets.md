# VS Code Live Diagnostics Mapping, Presets & `NOLINT` Governance

*Maps the 5 C++23 Safety Profiles (`P3081R1`, `P4222R3`, `D4296R0`, `D3390`), `P3471R4` Standard Library Hardening, and OpenSSF (2026) flags directly into sub-second VS Code Problems-pane diagnostics (`clangd` + `clang-tidy`) and CMake presets.*

## 1. Profile-to-VS Code Live Diagnostics & CMake Preset Mapping

When an agent edits C++ in VS Code, `.clangd` and `.clang-tidy` evaluate every translation unit on save/keystroke so violations surface immediately in the **Problems pane** before a full build runs:

| Safety Profile / Policy | Live `.clangd` Diagnostic Flags | Live `.clang-tidy` Checks (`WarningsAsErrors: '*'`) | Build / CI `CMakePresets.json` Enforcement |
| :--- | :--- | :--- | :--- |
| **`init` Profile** (`P4222R3`) | `-Wall -Wextra -Wuninitialized` | `cppcoreguidelines-init-variables`, `cppcoreguidelines-pro-type-member-init`, `bugprone-unhandled-self-assignment` | `release-openssf-hardened`: `-ftrivial-auto-var-init=zero`; `asan-ubsan-hardened`: `check_initialization_order=1` |
| **`type` Profile** (`P3081R1`, `D3390`) | `-Wold-style-cast -Wcast-qual -Wnon-virtual-dtor -Woverloaded-virtual` | `cppcoreguidelines-pro-type-const-cast`, `pro-type-reinterpret-cast`, `pro-type-cstyle-cast`, `pro-type-union-access`, `pro-type-vararg` | `-Werror` across all presets + UBSan `vptr` checks |
| **`bounds` Profile** (`P3081R1 §5, §8`) | `-Wunsafe-buffer-usage -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST` | `cppcoreguidelines-pro-bounds-pointer-arithmetic`, `pro-bounds-constant-array-index`, `bugprone-not-null-terminated-result` *(note: disable `pro-bounds-avoid-unchecked-container-access` because `P3471R4` stdlib hardening bounds-checks `span[]`/`vector[]`/`array[]` via fast traps rather than throwing `.at()`)* | `asan-ubsan-hardened`: `_LIBCPP_HARDENING_MODE_DEBUG` + `-fsanitize=address,local-bounds` |
| **`lifetime` & `invalidation`** (`D4296R0`, `D3390`) | `-Wlifetime-safety -Wdangling -Wdangling-gsl -Wreturn-stack-address` *(Clang 21 CLI also adds `-Xclang -flifetime-safety`)* | `bugprone-use-after-move`, `bugprone-dangling-handle`, `bugprone-return-const-ref-from-parameter`, `cppcoreguidelines-rvalue-reference-param-not-moved` | `asan-ubsan-hardened`: `detect_stack_use_after_return=1:detect_leaks=1` (or macOS `leaks --atExit`) |
| **`arithmetic` Profile** (`P3081R1 §7`) | `-Wconversion -Wsign-conversion` | `bugprone-narrowing-conversions`, `cert-err34-c`, `bugprone-misplaced-widening-cast` | `asan-ubsan-hardened`: `-fsanitize=undefined,implicit-integer-truncation,float-divide-by-zero` |
| **Concurrency & Realtime** | `-Wthread-safety -Wthread-safety-negative -Wfunction-effects` | `bugprone- spuriously-wake-up-functions`, `concurrency-*` | `tsan` preset (`-fsanitize=thread`) |

---

## 2. VS Code Extension & `compile_commands.json` Setup

1. **Use `llvm-vs-code-extensions.vscode-clangd` as sole C++ language server:**
   - Set `"C_Cpp.intelliSenseEngine": "disabled"` in `.vscode/settings.json` so Microsoft `cpptools` does not duplicate or fight `clangd` diagnostics.
   - Prefer Homebrew LLVM `clangd` (`21+` / `23+`) on macOS (`/opt/homebrew/opt/llvm/bin/clangd`) when available so `-Xclang -flifetime-safety` and latest `clang-tidy` checks run directly in the editor.
2. **Prevent rogue auto-includes & point to `compile_commands.json`:**
   - Always pass `"--header-insertion=never"` to `clangd.arguments`—otherwise `clangd` silently inserts internal detail headers (`<__mdspan/...>`) during autocomplete!
   - Configure CMake via `cmake --preset debug-strict` (which sets `CMAKE_EXPORT_COMPILE_COMMANDS=ON` in `build/debug-strict/compile_commands.json`), matched by `"--compile-commands-dir=${workspaceFolder}/build/debug-strict"`.

---

## 3. Quarantine & `NOLINT` Governance Rules

Because `resources/.clang-tidy` enables `cppcoreguidelines-pro-bounds-pointer-arithmetic` and `cppcoreguidelines-pro-type-reinterpret-cast` with `WarningsAsErrors: '*'`, **do not disable those checks project-wide** when writing a low-level FFI or arena helper. Instead:

1. **For `-Wunsafe-buffer-usage` (`clangd` / Clang Sema):** Bracket only the 3–10 line boundary helper in `#pragma clang unsafe_buffer_usage begin` / `end`.
2. **For `clang-tidy` inside that same audited boundary helper:** Use an explicit single-check `NOLINTNEXTLINE` with a mandatory proof rationale—**never** bare `// NOLINT` or wildcard `// NOLINT(*)`:

```cpp
#pragma clang unsafe_buffer_usage begin
template <class T>
[[nodiscard]] constexpr std::span<T>
unsafe_adopt_c_buffer(T* ptr, std::size_t actual_count) noexcept {
    if (ptr == nullptr || actual_count == 0uz) {
        return {};
    }
    // NOLINTNEXTLINE(cppcoreguidelines-pro-bounds-pointer-arithmetic) -- C-ABI entry invariant: caller proves ptr[0..actual_count)
    return std::span<T>{ptr, actual_count};
}
#pragma clang unsafe_buffer_usage end
```

3. **Mechanical Audit Command:** Reject any PR containing unannotated suppressions:
   ```sh
   ! grep -rnE '//[[:space:]]*NOLINT(\(\*\)|[[:space:]]*$)' include/ src/
   ```
