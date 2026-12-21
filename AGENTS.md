---
description: Non-negotiable project rules for Edgemont enforcing a .NET 10 DDD Modular Monolith (Edgemont.slnx) + ISO C++23 Universal Mathematical Planning Engine + C ABI interop + ASP.NET Core MVC + htmx 4 + Bootstrap 5.3 + PostgreSQL 19, mandatory activation of repository skills in .agents/skills, and maximum code commenting/documentation across every layer.
---

# Non-Negotiable Agent Rules — Edgemont

Edgemont is a **single-tenant .NET 10 DDD Modular Monolith (`Edgemont.slnx`)** backed by an **ISO C++23 Universal Mathematical Planning Engine (`native/engine`)**, an **ASP.NET Core MVC + htmx 4 + Bootstrap 5.3** hypermedia UI, and **PostgreSQL 19**. C# calls the native C++ planning engine across a portable, zero-allocation `extern "C"` ABI boundary (`planner_ffi.h`) using source-generated `[LibraryImport]` P/Invoke.

---

## 1. Facts on the Ground & Workspace Layout

- **Solution Root:** `Edgemont.slnx` (modern XML `.slnx` solution file) with `Directory.Build.props` and `Directory.Packages.props` (Central Package Management).
- **Ignore Rules:** `.gitignore` follows standard `.NET` + C++ + macOS/Windows conventions and ignores `deploy/.env`, `refs/`, and `apps/`.
- **Native Engines (`native/engine/` & `native/wheel_math/`):**
  - `native/engine/` — ISO C++23 Universal Mathematical Planning Engine (`gravity_planner` static library for CTest + `gravity_planner_shared` shared library `.dylib`/`.so`/`.dll` for .NET `[LibraryImport]` interop via `planner_ffi.h`). Implements deterministic CPM, Owen-scrambled Sobol QMC-PERT, RCPSP (Serial/Parallel SGS), comparative schedule ranking, box-budget projection, Stochastic Frontier Analysis (JLMS & Battese-Coelli), Householder-QR IRLS Gamma GLM, exact VaR/CVaR, CVaR MILP event-selection & budget-envelope optimization, Sobol/CRN EVPI priority gating, multi-posture comparative ranking, Pareto frontier filtering, Keeney-Raiffa multiplicative scaling $K$, and two-sided CUSUM drift detection.
  - `native/wheel_math/` — ISO C++23 + Boost.Math Prediction-Market Probability & Odds Engine (`wheel_math` shared library `.dylib`/`.so`/`.dll` via `wheel_math/*.h`). Implements all 14 domain forecasting archetypes (sports ratings/scores, elections, macroecon, assets/barriers, weather, counts/deadlines), simplex coherence & proper scoring rules (Brier, Log Loss, CRPS), and market microstructure/odds sizing (effective bid-ask, implied probability extraction, Baker-McHale shrinkage, multi-outcome Kelly).
- **Modular Monolith (`src/`):**
  - `src/Edgemont.SharedKernel/` — Pure DDD primitives (`Entity<TId>`, `AggregateRoot<TId>`, `ValueObject`, `Result`, `DomainError`, exact minor-unit `Money`, strongly typed UUIDv7 IDs, `DomainCategory`, `IClock`). Zero framework or I/O dependencies.
  - `src/Edgemont.Planning.Native/` — Cross-platform `.NET 10` `[LibraryImport]` + `[assembly: DisableRuntimeMarshalling]` interop layer, 64-byte-aligned scratch buffers (`NativeMemory.AlignedAlloc`), and stateless thread-safe wrappers for both `libgravity_planner` and `libwheel_math`.
  - `src/Edgemont.Persistence/` — Single-tenant PostgreSQL 19 (Npgsql) persistence infrastructure, SQL migration runner, RustFS S3 `ArtifactObjectStore`, and health checks.
  - `src/Modules/<Module>/` — Bounded contexts (`Ledger`, `Strategies`, `MarketEvents`, `Planning`, `Playbooks`, `Research`, `Settlements`), each split into `Edgemont.Modules.<Module>.Contracts` (narrow cross-module ports & DTOs) and `Edgemont.Modules.<Module>` (domain, application services, persistence, endpoints). Modules may **only** reference sibling `.Contracts` projects—never sibling implementations.
  - `src/Edgemont.Host/` — Single Composition Root (ASP.NET Core MVC + htmx 4 + Bootstrap 5.3 + `docs/PALETTE.md` theme + Workspace Home dashboard).
- **Tests (`tests/`):**
  - `tests/Edgemont.SharedKernel.Tests/` — xUnit v3 pure domain tests.
  - `tests/Edgemont.Planning.Native.Tests/` — xUnit v3 native ABI verification & concurrency tests against `libedgemont_planner`.
  - `tests/Edgemont.Architecture.Tests/` — Modular monolith boundary enforcement tests.
- **Reference Documentation (`docs/`):**
  - `docs/PALETTE.md` — Back-office Bootstrap 5.3 color palette source of truth.
- **Installed Skills:** `.agents/skills/` contains the authoritative skill catalog for C++20/23, CMake, C++/.NET interop, .NET/C#/ASP.NET Core, EF Core, xUnit, htmx 4, PostgreSQL 19, frontend linters, and defensive security.

---

## 2. Mandatory Skill Requirements

Before creating, modifying, or reviewing code in any layer, you **MUST** read and apply the corresponding skills from `.agents/skills/`.

### A. C++20/23 Planning Engine & Native Interop
Whenever working on C++ code, CMake configuration, numerical algorithms, or the C ABI boundary:
- `.agents/skills/cpp-iso-cpp23/SKILL.md`
- `.agents/skills/cpp-cmake-modules-and-project-architecture/SKILL.md`
- `.agents/skills/cpp-core-guidelines-and-modernization/SKILL.md`
- `.agents/skills/cpp-error-handling-and-contracts/SKILL.md`
- `.agents/skills/cpp-raii-move-semantics-and-smart-pointers/SKILL.md`
- `.agents/skills/cpp-compilers-portability-and-msvc/SKILL.md`
- `.agents/skills/cpp-verification-and-static-analysis/SKILL.md`
- `.agents/skills/cpp-secure-coding-and-hardening/SKILL.md`
- `.agents/skills/cpp-code-review/SKILL.md`
- **Planning, Optimization & Numerical Math:** `.agents/skills/cpp-universal-plan-architecture-mpc-and-adaptation/SKILL.md`, `.agents/skills/cpp-scheduling-graphs-and-discrete-event-simulation/SKILL.md`, `.agents/skills/cpp-resource-efficiency-frontiers-and-dual-optimization/SKILL.md`, `.agents/skills/cpp-probabilistic-forecasting-choice-and-qmc/SKILL.md`, `.agents/skills/cpp-linear-integer-and-stochastic-optimization/SKILL.md`, `.agents/skills/cpp-numerical-calculus-odes-and-quadrature/SKILL.md` (and `.agents/skills/cpp-simd-and-linear-algebra/SKILL.md` when vectorized or matrix operations apply).
- **C++ ↔ .NET Interop:** `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md`.

### B. .NET / C# / ASP.NET Core MVC
Whenever working on C# code, solution structure, ASP.NET Core MVC controllers/views, or tests:
- `.agents/skills/modern-csharp/SKILL.md`
- `.agents/skills/aspnet-core/SKILL.md`
- `.agents/skills/architecture/SKILL.md`
- `.agents/skills/code-analysis/SKILL.md`
- `.agents/skills/analyzer-config/SKILL.md`
- `.agents/skills/format/SKILL.md`
- `.agents/skills/code-review/SKILL.md`
- **Testing:** `.agents/skills/xunit/SKILL.md`, `.agents/skills/run-tests/SKILL.md`, and `.agents/skills/test-anti-patterns/SKILL.md`.
- **EF Core (when used):** `.agents/skills/entity-framework-core/SKILL.md` and `.agents/skills/optimizing-ef-core-queries/SKILL.md`.

### C. Hypermedia UI (Razor + htmx 4 + Bootstrap 5.3)
Whenever touching HTML, Razor views/partials, forms, or client-side interactivity:
- `.agents/skills/htmx-core-requests-and-swapping/SKILL.md`
- `.agents/skills/htmx-multi-target-history-and-boosting/SKILL.md`
- `.agents/skills/htmx-scripting-components-and-extensions/SKILL.md`
- `.agents/skills/htmx-security-debugging-and-migration/SKILL.md`
- `.agents/skills/htmx-streaming-and-realtime/SKILL.md` (when using SSE/WebSockets/streaming)

### D. PostgreSQL 19
Whenever touching SQL schemas, migrations, constraints, indexes, queries, or database configuration:
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md`
- `.agents/skills/postgresql-queries-and-dml/SKILL.md`
- `.agents/skills/postgresql-data-types-and-json/SKILL.md`
- `.agents/skills/postgresql-indexing-and-search/SKILL.md`
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md`
- `.agents/skills/postgresql-query-planning-and-performance/SKILL.md`
- `.agents/skills/postgresql-security-and-auth/SKILL.md`
- `.agents/skills/postgresql-19-migration-and-whats-new/SKILL.md`

> **Defensive Scope Only:** Security testing and exploitation-named skills in `.agents/skills/` (such as `exploiting-*`, `performing-*-attack-*`, and `testing-for-*`) are used strictly for defensive design reviews and local verification tests against Edgemont's own code and local dev containers.

---

## 3. Architectural Non-Negotiables

1. **Single-Tenant DDD Modular Monolith:** Edgemont is strictly single-tenant (no `tenant_id` columns or RLS ceremony). Bounded contexts live under `src/Modules/<Module>/` with compiler-enforced boundaries: modules may depend on `Edgemont.SharedKernel` and sibling `*.Contracts` projects, never on sibling implementation assemblies or cross-module SQL tables.
2. **ISO C++23 Planning Engine + Portable C ABI:** All mathematical planning kernels live in `native/engine/` and are exposed through `planner_ffi.h` (`extern "C"`, default-hidden symbol visibility with explicit `GRAVITY_PLANNER_API` exports, zero C++ exceptions or STL types across the FFI boundary, zero hot-path heap allocations via caller-owned 64-byte-aligned scratch buffers).
3. **Stateless, Thread-Safe Native Calls & Managed Interop:** Native functions are stateless and re-entrant so ASP.NET Core can invoke them concurrently without locking. `Edgemont.Planning.Native` uses `[assembly: DisableRuntimeMarshalling]`, source-generated `[LibraryImport]`, and `NativeMemory.AlignedAlloc(..., 64)` wrapped in strongly typed C# domain services that validate inputs before crossing the native boundary.
4. **Exact Monetary Precision at Rest:** Persisted monetary values use exact `long` (`BIGINT`) minor units + ISO-4217 currency (`Edgemont.SharedKernel.Money`). Conversion to IEEE 754 `double` is confined to the planning solver bridge.
5. **Hypermedia-First UI (ASP.NET Core MVC + htmx 4 + Bootstrap 5.3):** All server-rendered HTML is authored in ASP.NET Core MVC Razor views/partials + htmx 4 (`outerMorph`/`innerMorph`, `<hx-partial>`, explicit `:inherited`, `hx-status:*`, `Vary: HX-Request`) styled with `docs/PALETTE.md`. Never introduce React/Module Federation/Node SSR.
6. **PostgreSQL 19 Integrity & Strict Build Quality:** Use explicit constraints, appropriate indexes, `uuidv7` IDs, `timestamptz`, and parameterized queries. Maintain `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, security rules at `error`, and `CS1591` documentation enforcement on all non-test C# projects.

---

## 4. Verification Commands

```sh
# 1. Native C++23 planning engine (Debug + ASan/UBSan)
(cd native/engine && cmake --preset dev-debug && cmake --build --preset dev-debug && ctest --preset dev-debug --output-on-failure)
(cd native/engine && cmake --preset dev-san && cmake --build --preset dev-san && ctest --preset dev-san --output-on-failure)

# 2. Native C++23 probability & odds engine (Debug + ASan/UBSan)
(cd native/wheel_math && cmake --preset debug && cmake --build --preset debug && ctest --preset debug --output-on-failure)
(cd native/wheel_math && cmake --preset asan-ubsan && cmake --build --preset asan-ubsan && ctest --preset asan-ubsan --output-on-failure)

# 3. .NET 10 Modular Monolith build, xUnit v3 (Microsoft.Testing.Platform) tests, and format gate
dotnet build Edgemont.slnx
dotnet test --solution Edgemont.slnx
dotnet format Edgemont.slnx --verify-no-changes
```

---

## 5. Maximum Documentation & Code Commenting Standards (Every Layer)

No code change is complete until its documentation at every level is written and verified. Never treat documentation as a follow-up task.

Documentation exists so the author, contributors, and AI agents can understand what every part of Edgemont is doing without getting overwhelmed. Explain **why** something exists, **how** data flows through it, **when** to use it, **what constraints** apply, and **what can go wrong**—never write hollow paraphrases (`// Gets the user`) or marketing fluff.

### A. C++ Planning Engine (`**/*.hpp`, `**/*.h`, `**/*.cpp`)
1. **Header & Module Overview Docs:** Every public header and non-trivial implementation file MUST begin with a structured doc block covering:
   - Which mathematical planning subsystem it implements.
   - Mathematical formulation, data/control flow (include ASCII diagrams for multi-stage pipelines, quadrature/series switching thresholds, or state transitions).
   - Numerical stability, convergence, and thread-safety guarantees.
2. **C ABI (`extern "C"`) Contract Docs:** Every exported C function and POD struct MUST document parameter domains, buffer sizing/ownership rules, return/error status codes, and caller preconditions.
3. **Types, Functions & Helpers:**
   - Document **every** public class, struct (and non-obvious fields), enum, constant, and function using consistent Doxygen-style comments (`///` or `/** ... */`).
   - Document **every** non-trivial internal helper function and tricky numerical/algorithmic block so there are zero "magic" sections.

### B. .NET / C# Backend (`**/*.cs`)
1. **Subsystem & File-Level Headers:** Every project/namespace with non-trivial orchestration, interop, or domain logic MUST include clear architectural comments (or a local `README.md`) explaining responsibilities, data flow (with ASCII diagrams where helpful), and concurrency/lifetime guarantees.
2. **XML Documentation Comments (`///`):**
   - Document **every** public type, interface (plus every interface method contract), record/struct (and non-obvious properties/fields), enum, constant, and method using standard C# XML docs (`<summary>`, `<param>`, `<returns>`, `<exception>`, `<remarks>`).
   - Document **every** non-trivial private/internal helper method, P/Invoke marshaling rule, and edge-case invariant so there are zero "magic" sections.

### C. UI Views & Components (ASP.NET Core MVC Razor `**/*.cshtml` + htmx 4)
1. Every Razor partial view and ViewComponent MUST document its rendered DOM contract in a top-of-file Razor comment (`@* ... *@`): root element/ID (if targeted by htmx), expected htmx request/response headers and status codes, and swap behavior.
2. Document every client-side script or Web Component island's HTML attributes, dispatched DOM events, and `htmx.onLoad` lifecycle hooks.

### D. SQL Migrations (`**/*.sql`)
1. Every migration file MUST begin with a header comment explaining **why** the schema exists, which feature/module owns the tables, what concurrency/integrity invariants the constraints and indexes enforce, and rollback considerations.
