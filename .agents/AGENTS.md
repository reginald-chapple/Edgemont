---
description: Mandatory C++20/23 memory-safety constitution, C++/.NET interop discipline, and .NET 10 / C# 14 safe coding & verification rules for Edgemont.
---

# C++20/23 & .NET 10 Safe Coding Constitution (`Edgemont`)

These rules govern **how agents write, refactor, and verify every line of C++, C++/.NET interop, and C# code**. They are mandatory on every turn.

---

## 1. ISO C++23 Baseline, Naming & Syntax Guardrails

- **Strict ISO C++23 (`-std=c++23`):** Never rely on GNU extensions (`-std=gnu++23`). Every `.hpp`/`.h` header must use `#pragma once`, include all direct dependencies (self-contained syntax check), and never place `using namespace` at header global/namespace scope.
- **Identifier & Macro Hygiene (`NL.8`, `NL.9`):**
  - **Never** write reserved identifiers containing `__` anywhere or starting with `_` followed by an uppercase letter (`_Foo`).
  - Reserve `ALL_CAPS` strictly for preprocessor/build macros; write constants and enumerators as `inline constexpr` / `consteval` / `enum class` (`std::to_underlying`).
  - Use `PascalCase` for types/concepts, `snake_case` for functions/variables/namespaces, and a trailing underscore (`member_`) for non-public class data members. Attach `*` and `&` to the type (`const Widget& w`, one declaration per line).
- **Never Emit Unstandardized Draft C++26 / Circle Syntax:** Do **not** write `[[profiles::suppress(...)]]`, `[[uninit]]`, `[[ref_to_uninit]]`, `[[may_invalidate]]`, Circle `safe` / `^` borrows, or C++26 `pre(...)` / `post(...)` / `contract_assert(...)` in `-std=c++23` code. Enforce those exact invariants using the valid ISO C++23 constructs and compiler contracts below.

---

## 2. The 7-Tier Memory Allocation Hierarchy (`cpp-memory-allocation-playbook`)

Always choose the **lowest-numbered tier** that satisfies the object's lifetime:

1. **Automatic Local Value / NRVO (`T`):** Default to stack/member values and return by value. **Never** `return std::move(local);` (`-Wpessimizing-move`). Compose domain types under the **Rule of Zero** (declaring any destructor—even `= default`—silently suppresses implicit moves!).
2. **Fixed Inline Storage (`std::array<T, N>`):** Mandatory for compile-time-known bounds; zero heap allocations.
3. **Contiguous Owning Containers (`std::vector<T>`, `std::string`):** Call `.reserve(n)` when capacity is known and `.emplace_back(...)` for in-place construction. Prefer contiguous `std::vector<Node>` + `uint32_t` indices over pointer-chasing heap graphs.
4. **Exclusive Dynamic Ownership (`std::unique_ptr<T>`):** Allocate via `std::make_unique<T>` (or `std::make_unique_for_overwrite<std::byte[]>(n)` before I/O reads). Wrap C handles with **stateless `struct` deleters** (`sizeof == sizeof(void*)`) and C++23 `std::out_ptr` / `std::inout_ptr`.
5. **Non-Owning Borrows (`T&`, `const T&`, `T*`, `std::span<T>`, `std::mdspan`, `std::string_view`, `zstring_view`):** Default for parameters that inspect or mutate data without transferring/sharing ownership (`R.30`). **Never** take `const std::unique_ptr<T>&` or `const std::shared_ptr<T>&` as a read-only parameter.
6. **Arenas & Object Pools (`std::pmr` / `ScratchArena`):** Use `std::pmr::monotonic_buffer_resource`, `unsynchronized_pool_resource`, or pass-by-value `ScratchArena` on hot/per-epoch/real-time paths. Isolate thread-contended slots with `alignas(64)`.
7. **Shared Dynamic Ownership (`std::shared_ptr<T>` — Last Resort):** Use *only* for true non-hierarchical shared lifetime. **Type-level ownership cycles (`A` reaching `A` via `shared_ptr`, `std::function`, or `std::any`) are forbidden**—break back-edges at the type level with `std::weak_ptr<T>`, non-owning `T*` (when parent strictly outlives child), or integer handles.

- **Never Mix Allocation Families:** Never pair `new` with `free`/`delete[]`, `malloc` with `delete`, or over-aligned `operator new(sz, std::align_val_t)` / `NativeMemory.AlignedAlloc` with unaligned deallocation.

---

## 3. The 5 Enforced Safety Profiles (`cpp-safe-coding-profiles`)

1. **`init` Profile (Initialize-Once, `P4222R3`):**
   - Initialize every local variable at its point of declaration (`const` by default; use an immediately-invoked lambda `[&]() -> T { ... }()` for multi-branch `const` init).
   - Mark mutable non-local statics/thread-locals `constinit` (eliminating SIOF). Manage raw `std::byte` storage strictly via explicit `std::construct_at` and `std::destroy_at` (destroy once before memory reuse).
2. **`type` Profile (Type & Choice Safety, `P3081R1` / `D3390`):**
   - Ban C-style casts (`-Wold-style-cast`), `const_cast` (casting away `const`), C `va_list`, and naked `union` (use `std::variant` with exhaustive `Overloaded` visitation).
   - Ban `reinterpret_cast` in domain code (use `std::bit_cast<To>(from)` for value-representation punning; restrict `reinterpret_cast` strictly to `std::byte` / `std::uintptr_t` inside audited FFI/arena shims).
3. **`bounds` Profile (Spatial Safety & Quarantine, `P3081R1`):**
   - Ban raw pointer arithmetic (`p + i`, `++p`), raw pointer indexing (`p[i]`), and ad-hoc 2-arg `std::span(ptr, count)` in domain code (`-Wunsafe-buffer-usage`). Slice via `std::span{owner}.first(n)` or `.subspan(off, n)`.
   - **Never** pass `std::string_view::data()` to null-terminated C `const char*` APIs; require `zstring_view` or `const std::string&`.
   - Isolate unavoidable C-ABI, custom-arena, or SIMD pointer adoption inside minimal single-purpose helpers bracketed by `#pragma clang unsafe_buffer_usage begin` / `end` with an inline bounds-invariant proof comment.
4. **`lifetime` & `invalidation` Profile (Aliasing XOR Mutation, `P3081R1` / `D4296R0` / `D3390`):**
   - **Default-Deny Container Invalidation:** Never hold an iterator, reference, pointer, `std::span`, or `std::string_view` into a container across *any* potentially mutating operation on that container (`push_back`, `emplace`, `insert`, `erase`, `resize`, `reserve`, `clear`, `map::operator[]`). Re-index or complete reads before mutating.
   - **Ban All Post-Move Reads:** After `std::move(x)`, only destroy `x` or assign a new value to `x` (`bugprone-use-after-move`). Always **move-first-then-alias** (`dst = std::move(src); view = dst->slice();`).
   - Annotate view-returning methods/ctors with `[[clang::lifetimebound]]`, non-escaping pointer/callback params with `[[clang::noescape]]`, and custom types with `[[gsl::Owner]]` / `[[gsl::Pointer]]`.
5. **`arithmetic` Profile (Checked Integer & Allocation Math, `P3081R1`):**
   - Compile cleanly under `-Wconversion -Wsign-conversion`. Use `std::cmp_less` / `std::in_range` (`<utility>`) for mixed signed/unsigned comparisons, checked `narrow<To>(from)` for narrowing, and pre-operation overflow guards (`count > (SIZE_MAX - hdr) / sizeof(T)`) before allocation sizing.

---

## 4. Contracts, Failure-Response Policy & Hardening (`cpp-contracts-hardening-and-vscode-diagnostics`)

- **Preconditions, Invariants & Bounds Bugs -> Fail-Fast Trap:** Programmer bugs must terminate immediately (`__builtin_trap()` / `std::abort()`) paired with stdlib hardening (`_LIBCPP_HARDENING_MODE_FAST` in release, `_DEBUG` in test; GCC `_GLIBCXX_ASSERTIONS`; MSVC `/sdl`).
- **Never `observe` (Log-and-Continue) on UB & Never Throw from UB/Contract Checks (`P4306R1` / `P4308R1` / `P4318R1`):** Continuing past an invariant/bounds failure executes on corrupted state; throwing from precondition/implicit checks violates `noexcept` move/destructor guarantees (`std::terminate`).
- **Operational Failures -> Explicit Error Channels:** Return `std::expected<T, E>` for expected domain/parser/I/O failures, `std::error_code` at OS/no-alloc edges, and throw exceptions only when a constructor cannot establish its invariant. Mark move ctors, move assignment, and `swap` `noexcept`. Install `noexcept` `try/catch(...)` firewalls at all `extern "C"`, `.NET`, callback, thread, and coroutine boundaries.
- **Subset-of-Superset Invariance (`P3589R3`):** Assertion predicates must have **zero side effects** so valid code behaves identically across hardened and unhardened builds.

---

## 5. Two-Track `.NET` & `MSVC v180` Interop Discipline (`cpp-dotnet-interop-and-cli`)

- **Track 1 (Default — Cross-Platform `.NET 8/10+` `CoreCLR` / `NativeAOT` / `MAUI`):** Keep 100% of C++ in pure ISO C++23 behind an `extern "C"` Hourglass ABI (`__cdecl`, opaque handles, `noexcept` catch-all firewall, atomic `live_allocations`/`live_bytes` probes). Consume from C# via `[LibraryImport]` + `[DisableRuntimeMarshalling]`, wrap handles in `SafeHandleZeroOrMinusOneIsInvalid`, allocate 64-byte SIMD/`mdspan` buffers via `NativeMemory.AlignedAlloc(..., 64)`, and guard `[UnmanagedCallersOnly]` callbacks with `try/catch`.
- **Track 2 (Windows-Only `MSVC v180` `C++/CLI` `/clr:netcore`):** Isolate `/clr:netcore` in a thin adapter `.dll`, implement **both** `~ClassName()` (`Dispose`) and `!ClassName()` (`Finalize`), use `__nullptr` for native pointers vs. `nullptr` for managed handles, pin via scoped `cli::pin_ptr<T>`, and root callbacks via `msclr::auto_gcroot<T^>`.

---

## 6. VS Code Live Diagnostics, Verification Gate & Skill Routing

1. **VS Code Problems-Pane Discipline:** Keep code clean under live `clangd` + `clang-tidy` diagnostics (`native/engine/.clangd`, `native/wheel_math/.clangd`, and `.clang-tidy` from `.agents/skills/cpp-contracts-hardening-and-vscode-diagnostics/SKILL.md`). Never write bare `// NOLINT` or `NOLINT(*)`; suppressions require an exact check name and inline proof.
2. **Mandatory End-of-Slice Memory & Safety Gate:** Before declaring any modified `.h`, `.hpp`, `.hh`, `.hxx`, `.cpp`, `.cc`, `.cxx`, `.cs`, or `.csproj` slice complete, run:
   ```sh
   ./.agents/skills/cpp-verification-and-static-analysis/scripts/check_slice_memory.sh --changed
   ```
   A slice is **not complete** until `check_slice_memory.sh` exits `0`. For uncompilable snippets, run the Handle-to-Owner Provenance Table in `.agents/skills/cpp-code-review/references/memory-safety-audit.md`.
3. **On-Demand C++ Skill Routing (`.agents/skills/`):**
   - Enforcing `init`/`type`/`bounds`/`lifetime`/`arithmetic` profiles, `zstring_view`, or `#pragma clang unsafe_buffer_usage` quarantines -> **`cpp-safe-coding-profiles`**
   - Choosing storage/ownership tiers, breaking cycle topologies, alignment, or `std::pmr` arenas -> **`cpp-memory-allocation-playbook`**
   - Contract trap macros, `P3471` stdlib hardening, or bootstrapping VS Code `.clangd`/`.clang-tidy`/`CMakePresets.json` -> **`cpp-contracts-hardening-and-vscode-diagnostics`**
   - OpenSSF release binary/linker exploit mitigations, secrets, fuzzing, SBOMs -> **`cpp-secure-coding-and-hardening`**
   - Multi-pass Clang Sema/Static-Analyzer/`constexpr` oracle/sanitizer proofs -> **`cpp-verification-and-static-analysis`**

---

## 7. `.NET 10` / `C# 14` Mandatory Safe Coding & Verification Rules

1. **Compiler, Analyzer & Documentation Hygiene (`modern-csharp`, `code-analysis`, `analyzer-config`, `format`):**
   - Keep `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, security rules at `error`, nullable reference types enabled, and `CS1591` XML documentation clean on every non-test project. Never silence warnings with broad `#pragma warning disable` without an exact diagnostic ID and inline justification.
   - Keep production NuGet dependencies minimal (`Directory.Packages.props`); prefer BCL primitives (`ReadOnlySpan<T>`, `TensorPrimitives`, `NpgsqlDataReader`, `System.Text.Json`) over unnecessary packages.
2. **Native Interop & Resource Lifetime Safety (`cpp-dotnet-interop-and-cli`):**
   - All native P/Invoke declarations live in `Edgemont.Planning.Native` with `[assembly: DisableRuntimeMarshalling]` and source-generated `[LibraryImport]` (`CallConvCdecl`).
   - Always dispose `AlignedScratchBuffer` (`NativeMemory.AlignedAlloc(..., 64)` / `AlignedFree`), `NpgsqlConnection`, `NpgsqlCommand`, and `NpgsqlDataReader` deterministically via `using` / `await using`. Validate every span length, finiteness (`double.IsFinite`), and domain bound in C# before pinning (`fixed`) and crossing the C ABI.
3. **Domain, Concurrency & Data Integrity (`architecture`, `aspnet-core`, `postgresql-queries-and-dml`):**
   - **Modular Monolith Isolation:** Modules under `src/Modules/<Module>/` may only reference `Edgemont.SharedKernel`, `Edgemont.Planning.Native`, and sibling `*.Contracts` projects—never sibling implementations or foreign module SQL tables.
   - **Exact Money & Domain Errors:** Persist monetary amounts as exact `long` (`BIGINT`) minor units via `Edgemont.SharedKernel.Money`; convert to `double` only at the math-solver boundary. Return `Result` / `Result<T>` for expected domain/validation failures rather than throwing exceptions for control flow.
   - **Async & SQL Safety:** Propagate `CancellationToken` end-to-end on all async I/O and test methods (`TestContext.Current.CancellationToken` in xUnit v3). Never use `.Result` / `.Wait()` on async tasks, and never interpolate user input into SQL identifiers or values—use parameterized `Npgsql` commands exclusively.
4. **Mandatory `.NET` End-of-Slice Verification & Code Review Gate (`xunit`, `run-tests`, `test-anti-patterns`, `code-review`):**
   ```sh
   dotnet build Edgemont.slnx
   dotnet test --solution Edgemont.slnx
   dotnet format Edgemont.slnx --verify-no-changes
   ```
   A C# slice is **not complete** until all three commands exit `0` and a `.agents/skills/code-review/SKILL.md` review has verified zero regressions, boundary drift, or missing tests.
