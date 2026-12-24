# Edgemont Power Mode — Portable `fola` Formula Engine & Modeling Workbench (`DSL.md`)

> **Schedule Note:** This feature is planned as a **post-End-to-End-Test addition** after the core Edgemont vertical slices and E2E verification are complete. This document is the single source of truth for integrating the standalone ISO C++23 **`fola`** formula engine (`refs/fola/` -> `native/fola/`) with Edgemont's native math engines (`libwheel_math`, `libgravity_planner`), `.NET 10` modular monolith, and ASP.NET Core MVC + htmx 4 UI.

---

## 1. Architectural Shift: Portable `fola` Core + Razor-Thin Host

Rather than writing a C#-only parser/evaluator that locks the formula language to `.NET`, Edgemont promotes **`fola`** (`refs/fola/`) as a **standalone, language-agnostic ISO C++23 engine** alongside `native/engine` and `native/wheel_math`:

- **100% Portable Core (`native/fola/`):** Lexer, flat-arena AST, parser, printer, stateless `fola::eval::Evaluator`, `BindingContext` (zero-copy `std::span<const double>` / `std::mdspan`), `BasicScratchArena`, `ArrayLift`, cycle-free `LET`/`LAMBDA`/`MAP`/`REDUCE`/`SCAN`/`BYROW`/`BYCOL`, work/recursion/matrix budgets, and the full math, statistics, probability distributions, ETS forecasting, financial, logical, lookup, engineering, and dynamic-array function catalog—already built to Edgemont's exact C++23 memory-safety constitution (`-Wunsafe-buffer-usage -Wdangling-gsl -Wthread-safety -fno-fast-math`).
- **Native-to-Native Domain Composition:** Edgemont's `libwheel_math` (`PYTHAGOREAN_EXP`, `PYTHAGENPAT`, `LOG5`, `ELO`, `DIXON_COLES`, `KELLY`, `BRIER`, etc.) and `libgravity_planner` (`VAR_CVAR`, `BOX_PROJECT`, `EVPI_GATE`, `SOBOL_NORMALS`) register directly into `fola::functions::FunctionRegistry` under `FunctionCategory::Custom`. A composed pipeline over 10,000 rows executes **entirely inside native C++ in a single FFI crossing**, with zero managed↔native round-trip chatter.
- **Portable Hourglass C ABI (`fola_ffi.h`):** Any host language (`.NET 10`, Python, Rust, Swift, Go, CLI) consumes `libfola` through the exact same `extern "C"` boundary.
- **Razor-Thin C# Host (`Edgemont.Modules.Workbench`):** C# handles only what belongs in the application tier—allow-listed dataset resolution through module `*.Contracts` (`NpgsqlDataReader` → contiguous `double[]`), saved formula persistence, and ASP.NET Core MVC + htmx 4 rendering.

### End-to-End 4-Layer Architecture

```text
┌────────────────────────────────────────────────────────────────────────────┐
│  UI Layer: ASP.NET Core MVC + htmx 4 + Bootstrap 5.3 (/Workbench)          │
│  Formula editor -> hx-post -> 200 <hx-partial> (result) | 422 (caret err)  │
└───────────────────────────────────┬────────────────────────────────────────┘
                                    │ Formula UTF-8 text + optional strategy
                                    ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  Layer 1 & 2 (Thin C# Orchestrator — Edgemont.Modules.Workbench)           │
│  1. Call fola_extract_identifiers() -> referenced variable names           │
│  2. Validate each Dataset.Column against compile-time allow-list           │
│  3. Stream owning module's IFormulaDatasetProvider (*.Contracts) via       │
│     NpgsqlDataReader (READ ONLY tx, row cap, BIGINT cents -> double $)     │
│     directly into contiguous double[] buffers                              │
└───────────────────────────────────┬────────────────────────────────────────┘
                                    │ Single [LibraryImport] call
                                    │ (fixed double* spans + UTF-8 formula)
                                    ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  Layer 3: Portable Hourglass C ABI (fola_ffi.h + Edgemont.Planning.Native) │
│  - [assembly: DisableRuntimeMarshalling] + [LibraryImport] (CallConvCdecl) │
│  - Opaque fola_registry_t* / fola_result_t* wrapped in SafeHandle          │
│  - noexcept try/catch(...) firewall, atomic live_allocations probes        │
└───────────────────────────────────┬────────────────────────────────────────┘
                                    │ Zero-copy std::span<const double>
                                    ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  Layer 4: Standalone ISO C++23 Engines (native/)                           │
│  - native/fola/        (Lexer, AST, Evaluator, ArrayLift, 500+ functions)  │
│  - native/wheel_math/  (Registered via FunctionCategory::Custom)           │
│  - native/engine/      (Registered via FunctionCategory::Custom)           │
└────────────────────────────────────────────────────────────────────────────┘
```

---

## 2. Mandatory `.agents/skills` Governance

Before creating, modifying, or reviewing any code for this feature, load and apply the corresponding skills from `.agents/skills/`:

### A. C++23 Safe Coding, `fola_ffi.h` & Native Registration (Slices W1–W2)
- `.agents/skills/cpp-iso-cpp23/SKILL.md`
- `.agents/skills/cpp-cmake-modules-and-project-architecture/SKILL.md`
- `.agents/skills/cpp-core-guidelines-and-modernization/SKILL.md`
- `.agents/skills/cpp-safe-coding-profiles/SKILL.md` — `init`/`type`/`bounds`/`lifetime`/`arithmetic` profiles and `#pragma clang unsafe_buffer_usage` quarantines at the C ABI shim.
- `.agents/skills/cpp-memory-allocation-playbook/SKILL.md` — 7-tier allocation hierarchy, `ScratchArena`, zero ownership cycles.
- `.agents/skills/cpp-contracts-hardening-and-vscode-diagnostics/SKILL.md` — fail-fast traps, stdlib hardening, clean `.clangd` / `.clang-tidy`.
- `.agents/skills/cpp-error-handling-and-contracts/SKILL.md` — `noexcept` `try/catch(...)` firewall on every `extern "C"` function.
- `.agents/skills/cpp-raii-move-semantics-and-smart-pointers/SKILL.md`
- `.agents/skills/cpp-compilers-portability-and-msvc/SKILL.md`
- `.agents/skills/cpp-verification-and-static-analysis/SKILL.md` — mandatory `./.agents/skills/cpp-verification-and-static-analysis/scripts/check_slice_memory.sh --changed`.
- `.agents/skills/cpp-secure-coding-and-hardening/SKILL.md`
- `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md` — Hourglass `extern "C"` ABI, `SafeHandleZeroOrMinusOneIsInvalid`, `[DisableRuntimeMarshalling]`, `[LibraryImport]`, `fixed (double* p = span)`, atomic `live_allocations` probes.
- `.agents/skills/cpp-code-review/SKILL.md`

### B. `.NET 10` / `C# 14` Modular Monolith & ASP.NET Core (Slices W3–W5)
- `.agents/skills/modern-csharp/SKILL.md`
- `.agents/skills/architecture/SKILL.md` — `Edgemont.Modules.Workbench` may only reference `Edgemont.SharedKernel`, `Edgemont.Planning.Native`, `Edgemont.Persistence`, and `*.Contracts`; zero cross-module SQL table reads.
- `.agents/skills/aspnet-core/SKILL.md`
- `.agents/skills/code-analysis/SKILL.md`, `.agents/skills/analyzer-config/SKILL.md`, `.agents/skills/format/SKILL.md`

### C. PostgreSQL 19 & Allow-Listed Dataset Resolver (Slice W3)
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` — `0010_workbench_saved_formulas.sql` (`uuidv7()`, `timestamptz`).
- `.agents/skills/postgresql-queries-and-dml/SKILL.md` — parameterized `NpgsqlDataReader` streaming into contiguous `double[]`.
- `.agents/skills/postgresql-data-types-and-json/SKILL.md` — explicit `BIGINT` minor-unit `Money` → major-unit `double` scaling at the solver boundary.
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` — `READ ONLY` transactions and `statement_timeout`.
- `.agents/skills/postgresql-indexing-and-search/SKILL.md`
- `.agents/skills/postgresql-security-and-auth/SKILL.md`

### D. Hypermedia UI — Razor + htmx 4 + Bootstrap 5.3 (Slice W4)
- `.agents/skills/htmx-core-requests-and-swapping/SKILL.md`
- `.agents/skills/htmx-multi-target-history-and-boosting/SKILL.md`
- `.agents/skills/htmx-scripting-components-and-extensions/SKILL.md`
- `.agents/skills/htmx-security-debugging-and-migration/SKILL.md`

### E. Defensive Security, Testing & Mandatory Pre-Completion Code Review (All Slices)
- `.agents/skills/xunit/SKILL.md`, `.agents/skills/run-tests/SKILL.md`, `.agents/skills/test-anti-patterns/SKILL.md`
- `.agents/skills/exploiting-sql-injection-vulnerabilities/SKILL.md` *(defensive verification only)* — verify allow-listed dataset resolution rejects every SQLi payload.
- `.agents/skills/testing-for-xss-vulnerabilities/SKILL.md` *(defensive verification only)* — verify formula text, error diagnostics, and saved names are strictly HTML-encoded and `hx-ignore`d.
- `.agents/skills/code-review/SKILL.md`

---

## 3. Native Engine Layout & Portable `fola_ffi.h` Contract

### 3.1 Unified Native Super-Build & Single Shared Binary (`libedgemont_native`)

Keep `native/engine/`, `native/wheel_math/`, and `native/fola/` as **separate static sub-libraries** (preserving 1-to-1 sync with their standalone upstream repos), and consolidate their build & deployment under a single top-level `native/CMakeLists.txt` + `native/CMakePresets.json`:

```text
native/
├── CMakeLists.txt           <-- Single top-level build + unified CTest run
├── CMakePresets.json        <-- Unified dev-debug / dev-san / release presets
├── engine/                  <-- Static lib (gravity::) — untouched upstream layout
├── wheel_math/              <-- Static lib (wheel_math::) — untouched upstream layout
├── fola/                    <-- Static lib (fola::) + portable include/fola/ffi.h
└── edgemont_native/         <-- Thin glue: registers wheel_math + engine into fola::Custom,
                                 statically links all 3 -> ONE libedgemont_native.{dylib,so,dll}
```

- **Symbol Isolation:** Compile internal C++ units with `-fvisibility=hidden` (`CXX_VISIBILITY_PRESET hidden`) and export **only** the `extern "C"` ABI functions from `planner_ffi.h`, `wheel_math/*.h`, and `fola/ffi.h` (plus `fola_edgemont_registry_create()`).
- **Zero Multi-DLL / `RPATH` Friction:** `Edgemont.Planning.Native` resolves and loads **one** shared binary (`libedgemont_native`) instead of coordinating 3–4 `.dylib`/`.so`/`.dll` files across macOS `@loader_path`, Linux `$ORIGIN`, and Windows `PATH`.
- **Direct Static Composition:** `fola` calling `wheel_math` and `gravity_planner` compiles down to direct in-binary static calls (LTO-eligible) with zero cross-DLL symbol hops.
- **Standalone Portability Preserved:** `native/fola/` retains its own standalone `CMakeLists.txt` and `include/fola/ffi.h` with zero Edgemont coupling so it can still be dropped into any other language or project unchanged.

### 3.2 Portable Hourglass C ABI (`fola/ffi.h`)
Following `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md`, every exported symbol uses `FOLA_API` / `FOLA_CALL` (`__cdecl`), `noexcept` `try/catch(...)` firewalls, and opaque handles:

| C ABI Function | Purpose |
| :--- | :--- |
| `fola_abi_version()` | Startup ABI compatibility check. |
| `fola_live_allocations()` / `fola_live_bytes()` | Leak-detection probes verified by CTest & xUnit v3 tests. |
| `fola_registry_default()` / `fola_registry_destroy(h)` | Obtain default (or Edgemont-extended) immutable `FunctionRegistry` handle. |
| `fola_registry_count(reg)` / `fola_registry_get_spec(reg, idx, out)` | Enumerate `FnSpec` metadata (name, category, arity, signature, description) to drive UI autocomplete/docs in *any* host. |
| `fola_extract_identifiers(formula_utf8, len, out_buf, ...)` | Parse formula AST and return deduplicated free variable identifiers (e.g., `Settlements.NetPnl`) so Layer 2 only queries referenced columns. |
| `fola_bindings_create()` / `fola_bindings_destroy(b)` | Per-request `BindingContext` handle. |
| `fola_bindings_set_scalar(b, name, val)` | Bind a finite `double`. |
| `fola_bindings_set_vector(b, name, data_ptr, len, orientation)` | Zero-copy `std::span<const double>` bind (caller pins `double[]` for the duration of `fola_eval`). |
| `fola_bindings_set_matrix(b, name, data_ptr, rows, cols)` | Zero-copy `ConstMatrixView` (`std::mdspan`) bind. |
| `fola_eval(reg, bindings, formula_utf8, len, options, &out_result)` | Parse + evaluate using `Evaluator` + `BasicScratchArena`, enforcing `max_recursion_depth`, `max_matrix_elements`, and work budget. |
| `fola_result_kind(res)` / `fola_result_as_scalar(res)` / `fola_result_matrix_view(res, ...)` / `fola_result_error(res, ...)` / `fola_result_destroy(res)` | Inspect typed `NumericValue` (`Empty`, `Number`, `Bool`, `Text`, dense `Matrix`, heterogeneous `ValueArray`) or structured `FormulaError` + source offset/length, then release deterministically. |

### 3.3 Edgemont Domain Functions Registered via `FunctionCategory::Custom`
Because `fola::functions::FunctionRegistry` supports `FnSpec::scalar_args` automatic broadcasting, registering scalar domain kernels automatically vectorizes them over `Matrix` / column inputs in native C++:

| Category | Custom Functions Registered in `native/edgemont_native/` | Backing Engine |
| :--- | :--- | :--- |
| **Sports & Ratings** | `PYTHAGOREAN_EXP(pf, pa, [gamma], [shift])`, `PYTHAGENPAT(pf, pa, games)`, `LOG5(pa, pb, [h])`, `ELO(ra, rb, [h], [scale])`, `GLICKO1(ra, rda, rb, rdb)`, `PLACKETT_LUCE(logits)`, `BTD(bh, ba, h, nu)`, `DIXON_COLES(lh, ma, [rho])`, `SKELLAM(lh, la)` | `libwheel_math` |
| **Elections, Macro, Assets, Weather & Counts** | `ORDERED_PROBIT`, `GAUSSIAN_BRACKETS`, `SKEW_NORMAL_BRACKETS`, `STUDENT_T_BRACKETS`, `GBM_BRACKETS`, `MERTON_BRACKETS`, `SINGLE_BARRIER`, `DOUBLE_BARRIER`, `EMOS_TEMP`, `GEV_BRACKETS`, `POISSON_BRACKETS`, `NEGBIN_BRACKETS`, `WEIBULL_COND`, `COMPETING_RISKS` | `libwheel_math` |
| **Coherence, Scoring & Sizing** | `LUCE_NORM(worths)`, `SOFTMAX(logits, [inv_temp])`, `BRIER(p, y)`, `EFFECTIVE_QUOTE(bid, ask, fee, [model])`, `IMPLIED_PROBS(...)`, `BAKER_MCHALE(mu, var, ask)`, `KELLY(probs, asks, ...)` | `libwheel_math` |
| **Payout Filtering & Screening** | `PAYOUT_SCORE(ask, bid, ask_sz, bid_sz, fee, model, vol_24h, oi, secs, envelope)`, `BREAK_EVEN(price, fee, model)`, `NET_PAYOUT(price, fee, model, contracts, [hold])` | `libwheel_math` |
| **Planning & Risk** | `VAR_CVAR(losses, [alpha], [probs])`, `BOX_PROJECT(raw, lo, hi, cost, budget)`, `EVPI_GATE(utilities, alts, scenarios, info_cost)`, `SOBOL_NORMALS(samples, dims, [seed])` | `libgravity_planner` |

> **Multi-value outputs in `fola`:** Native functions returning structs (e.g., `DIXON_COLES` → `{home_win, draw, away_win}`, `VAR_CVAR` → `{alpha, var, cvar, mean_loss}`) return a `1 x K` `Matrix` (or labelled `2 x K` `ValueArray` / indexed helpers like `INDEX(DIXON_COLES(1.65, 1.10, -0.08), 1)`), seamlessly composable with `fola`'s built-in `LET`, `INDEX`, `CHOOSECOLS`, `MAP`, and `BYROW`.

---

## 4. Formula Examples (All Native `fola` Syntax + Edgemont Custom Functions)

```text
// 1. Sports win probability with dynamic Pythagenpat exponent
=PYTHAGOREAN_EXP(750, 680, PYTHAGENPAT(750, 680, 162))

// 2. Composing Dixon-Coles -> Kelly sizing in one native pass
=LET(
    dc, DIXON_COLES(1.65, 1.10, -0.08),
    p_home, INDEX(dc, 1),
    KELLY(p_home, 0.52)
)

// 3. Custom model from live Edgemont settlements using fola stats + gravity_planner CVaR
=LET(
    pnl, Settlements_NetPnl,
    mu, AVERAGE(pnl),
    sd, STDEV.S(pnl),
    risk, VAR_CVAR(-pnl, 0.95),
    HSTACK(mu, sd, mu / sd, INDEX(risk, 3))
)

// 4. Custom vectorized logistic model over a bound column + Brier evaluation
=LET(
    z, (FeatureA - AVERAGE(FeatureA)) / STDEV.S(FeatureA),
    p, 1 / (1 + EXP(-(0.45 * z - 0.15))),
    AVERAGE(BRIER(p, Outcome))
)
```

*(Note: `fola` already supports `LET`, `LAMBDA`, `MAP`, `REDUCE`, `SCAN`, `BYROW`, `BYCOL`, `HSTACK`, `VSTACK`, `INDEX`, `FILTER`, `SORT`, `FORECAST.ETS`, `NORM.DIST`/`NORM.INV`, `T.DIST`/`T.INV`, `BETA.DIST`/`BETA.INV`, `GAMMA.DIST`/`GAMMA.INV`, `POISSON.DIST`, `BINOM.DIST`, `NPV`/`IRR`/`XIRR`, and 500+ Excel-parity functions out of the box.)*

---

## 5. Modular Monolith Placement & Layer 2 Data Resolver (C#)

### 5.1 Managed Interop (`src/Edgemont.Planning.Native/`)
- Update `NativeLibraryBootstrap.cs`, `PlannerNativeMethods.cs`, and `WheelMathNativeMethods.cs` to resolve the single unified **`edgemont_native`** library (`libedgemont_native.{dylib,so,dll}`), eliminating multi-library loading.
- Add `FolaNativeMethods.cs` (`[LibraryImport("edgemont_native")]`, `[assembly: DisableRuntimeMarshalling]`), `SafeFolaHandles.cs` (`SafeHandleZeroOrMinusOneIsInvalid` for registry, bindings, and result handles), and `IFolaFormulaEngine` / `FolaFormulaEngine.cs`.
- Pin all `ReadOnlyMemory<double>` / `double[]` bindings with `fixed (double* p = ...)` for the exact duration of `fola_eval`, guaranteeing zero-copy handoff and deterministic cleanup.

### 5.2 New Bounded Context (`src/Modules/Workbench/`)
- `src/Modules/Workbench/Edgemont.Modules.Workbench.Contracts/`
  - `IFormulaDatasetProvider`, `FormulaDatasetDescriptor`, `FormulaColumnDescriptor`.
  - `IWorkbenchModule`, `EvaluateFormulaRequest`, `EvaluateFormulaResponse`, `SavedFormulaDto`.
- `src/Modules/Workbench/Edgemont.Modules.Workbench/`
  - References ONLY `Edgemont.SharedKernel`, `Edgemont.Planning.Native`, `Edgemont.Persistence` (for `workbench_saved_formulas`), and `Edgemont.Modules.Workbench.Contracts`.
  - Resolves free identifiers extracted by `fola_extract_identifiers()` against registered `IEnumerable<IFormulaDatasetProvider>` implementations (wired in `Edgemont.Host`).
- `tests/Edgemont.Modules.Workbench.Tests/` + updated `tests/Edgemont.Architecture.Tests/`.

### 5.3 Allow-Listed Dataset Providers & Safety Guardrails
Each owning module (`Ledger`, `Settlements`, `MarketEvents`, `Playbooks`) implements `IFormulaDatasetProvider`:
- **Compile-time `switch` allow-list** mapping canonical binding names (e.g., `Settlements_NetPnl`, `Ledger_Amount`, `MarketEvents_BestAsk`) to static parameterized SQL—user input **never** enters SQL identifiers.
- **`NpgsqlDataReader` streaming** straight into a pre-sized `double[]` inside `SET TRANSACTION READ ONLY` with `statement_timeout = '2000ms'` and hard row cap (`LIMIT 100000`).
- **Explicit `Money` conversion** (`BIGINT` minor units → major-unit `double`) declared in `FormulaColumnDescriptor.Unit` so values are never silently off by 100×.
- **Saved Formulas Migration:** `src/Edgemont.Persistence/Migrations/0010_workbench_saved_formulas.sql` (`uuidv7()`, `timestamptz`, name, description, formula text, optional `strategy_id`).

---

## 6. Hypermedia UI (`ASP.NET Core MVC` + `htmx 4` + `Bootstrap 5.3`)

- **Route:** `/Workbench` (`WorkbenchController` + `Views/Workbench/`).
- **htmx 4 Contract:**
  - `hx-post="/Workbench/Evaluate"`, `hx-target="#workbench-result"`, `hx-swap="innerMorph"`, `hx-disable` during flight, `hx-sync="this:replace"`, `Vary: HX-Request`.
  - **`200 OK`:** `<hx-partial>` rendering Scalar KPI card, dense Matrix / Vector summary stats + paginated preview table, or heterogeneous `ValueArray` grid.
  - **`422 Unprocessable Entity` (`hx-status:422`):** inline diagnostic partial highlighting the exact source offset/caret from `fola` with plain-English guidance.
  - **Searchable Function Catalog:** generated dynamically from `fola_registry_get_spec()` (zero duplicated docs between C++ and C#!).
  - **Security:** All echoed formulas, saved names, and error snippets are Razor HTML-encoded and wrapped in `hx-ignore` under strict CSP + CSRF anti-forgery headers.

---

## 7. Phased Implementation Roadmap (Post-E2E Test)

Execute strictly in sequence; every slice must pass the Exit Gate in Section 8 and `.agents/skills/code-review/SKILL.md`:

### Slice W1 — Promote `native/fola/`, Build Portable `fola_ffi.h` & Consolidate `libedgemont_native`
- **Deliverables:**
  - Promote `refs/fola/` → `native/fola/` with standalone `include/fola/ffi.h` + `src/ffi/fola_ffi.cpp`.
  - Add top-level `native/CMakeLists.txt`, `native/CMakePresets.json`, and `native/edgemont_native/` statically linking `engine`, `wheel_math`, and `fola` into a single `libedgemont_native.{dylib,so,dll}` (`-fvisibility=hidden`, exporting only the `extern "C"` ABIs).
  - CTest ABI & leak-probe suite (`fola_live_allocations() == 0`).
- **Acceptance Criteria:** Single unified `native/` CMake build + CTest passes cleanly under Debug (`-Werror`), ASan+UBSan, and `check_slice_memory.sh --changed`; zero Edgemont coupling inside `native/fola/`.

### Slice W2 — Custom Function Registration Shim & Managed `[LibraryImport]` Bridge
- **Deliverables:** Register `libwheel_math` + `libgravity_planner` functions into `FunctionCategory::Custom` inside `native/edgemont_native/`; point `Edgemont.Planning.Native` at `edgemont_native` and add `FolaNativeMethods.cs`, `SafeFolaHandles.cs`, and `FolaFormulaEngine.cs`; xUnit v3 ABI & multi-threaded concurrency tests in `Edgemont.Planning.Native.Tests`.
- **Acceptance Criteria:** Existing `PlanningMathEngine` & `WheelMathEngine` tests stay 100% green against `libedgemont_native`, and composed formulas (`PYTHAGOREAN_EXP` → `LOG5` → `KELLY`, `DIXON_COLES`, `VAR_CVAR`, `NORM.INV`, `FORECAST.ETS`) pass numerical tolerance, error-handling, and concurrent stress tests with zero handle leaks.

### Slice W3 — `Edgemont.Modules.Workbench` & Allow-Listed Layer 2 Dataset Providers
- **Deliverables:** `Edgemont.Modules.Workbench.Contracts`, `Edgemont.Modules.Workbench`, `IFormulaDatasetProvider` in `Ledger`/`Settlements`/`MarketEvents`/`Playbooks`, `0010_workbench_saved_formulas.sql`, `Edgemont.Modules.Workbench.Tests`, and `Edgemont.Architecture.Tests` updates.
- **Acceptance Criteria:** Zero cross-module SQL; `Money` scaling verified; `READ ONLY` tx + row cap + timeout enforced; SQL-injection negative tests pass.

### Slice W4 — ASP.NET Core MVC + htmx 4 Power Mode Workbench UI
- **Deliverables:** `WorkbenchController`, Razor views/partials (`Index`, `_ResultPartial`, `_ErrorPartial`, `_CatalogPartial`, `_SavedListPartial`), `_Layout.cshtml` navigation link.
- **Acceptance Criteria:** `200` `<hx-partial>` result rendering, `422` caret diagnostics, live `fola_registry_get_spec()` function reference drawer, saved formulas CRUD, and XSS/CSP tests passing.

### Slice W5 — Payout-Based Filter & Recommendation Engine (`docs/FLITER_THEORY.md`)
- **Goal:** Make the two-stage payout-economics theory in [FLITER_THEORY.md](FLITER_THEORY.md) reality by extending `native/wheel_math` (reusing its existing venue fee models, de-vigged implied probabilities, Baker–McHale shrinkage, and Kelly sizing rather than duplicating them in a separate library) and wiring the outputs across Markets Filter, Goal Plan, Playbook, and Workbench.
- **Deliverables:**
  - **Native (`native/wheel_math/include/wheel_math/odds.h` + `src/odds.cpp`):**
    - Add **direction-neutral payout screening** (`wheel_math_payout_filter_score` + batch screening): scores candidates in `[0, 1]` from venue-adjusted fee/spread friction, executable top-of-book depth coverage vs. strategy envelope, log-scaled 24h volume & open interest, and time-to-resolution, emitting structured exclusion reason codes for funnel counts.
    - Add **directional payout profile & recommendation summary** (`wheel_math_payout_profile` / `wheel_math_payout_recommend`): all-in cost, hold-to-resolution vs. early-exit net payout, net ROI, unified break-even probability ($p_{\text{be}} = \text{cost} / \text{net\_win}$), YES/NO side evaluation (using $1 - p$ on the NO side), net-profit Kelly odds ($b = (\text{net\_win} - \text{cost}) / \text{cost}$), and envelope-capped whole-contract sizing across Kalshi variance (per-order rounding), Polymarket flat-on-profit, and Polymarket flat-on-notional fee models.
    - Export via clean `extern "C"` POD structs inside `libedgemont_native` (elementwise conversion in batch paths—zero `reinterpret_cast` UB, strict `std::isfinite` boundary validation).
  - **Workbench (`native/edgemont_native/`):** Register `PAYOUT_SCORE`, `BREAK_EVEN`, and `NET_PAYOUT` into `fola::functions::FunctionCategory::Custom`.
  - **Managed & App Wiring:** Expose via `IWheelMathEngine` in `Edgemont.Planning.Native`, then wire into:
    1. **Markets Filter (`MarketEvents` / `Planning`):** rank synced candidates by payout quality and populate plain-English `FilterFunnelCountsDto` exclusion reasons.
    2. **Goal Plan (`Planning`):** pass fee-adjusted payout quality/friction into CVaR MILP event selection.
    3. **Playbook (`Playbooks`):** display net payout, net ROI, break-even probability, and expected dollar profit on the trade confirmation view.
- **Acceptance Criteria:**
  - CTest + xUnit v3 invariants verified across all 3 fee models: Kelly reduces to `0` at $p = p_{\text{be}}$; NO-side evaluation is symmetric under $(p, \text{ask}, \text{bid}) \leftrightarrow (1 - p, 1 - \text{bid}, 1 - \text{ask})$; `filter_score` is monotone in each component; batch output matches N scalar calls; ASan/UBSan and `check_slice_memory.sh --changed` exit `0`.

### Slice W6 — Adversarial Hardening & Final Sign-Off
- **Deliverables:** Hostile formula / resource-budget tests (`max_recursion_depth`, `max_matrix_elements`, oversized UTF-8), parallel HTTP stress tests, complete XML/Doxygen/Razor/SQL documentation audit, and final code review sign-off.

---

## 8. Mandatory Verification & Exit Gate Commands

```sh
# 1. Unified Native C++23 gate (builds & tests engine + wheel_math + fola -> libedgemont_native)
(cd native && cmake --preset dev-debug && cmake --build --preset dev-debug && ctest --preset dev-debug --output-on-failure)
(cd native && cmake --preset dev-san && cmake --build --preset dev-san && ctest --preset dev-san --output-on-failure)

# 2. C++ memory-safety slice gate
./.agents/skills/cpp-verification-and-static-analysis/scripts/check_slice_memory.sh --changed

# 3. .NET 10 Modular Monolith build, xUnit v3 tests, and formatting gate
dotnet build Edgemont.slnx
dotnet test --solution Edgemont.slnx
dotnet format Edgemont.slnx --verify-no-changes
```
