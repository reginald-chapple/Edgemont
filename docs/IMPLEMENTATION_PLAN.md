# Edgemont Implementation Plan — `.NET 10` Modular Monolith + `C++23` Native Engines

Edgemont is a **single-tenant, Strategy-centered decision, planning, forecasting, and double-entry trading-ledger workspace** built on:

- **Backend:** `.NET 10` (`C# 14`) DDD Modular Monolith (`Edgemont.slnx`) with compiler-enforced `*.Contracts` module boundaries.
- **Native Math Engines (ISO C++23 + Portable `extern "C"` ABI via `[LibraryImport]`):**
  - `native/engine/` (`libgravity_planner`) — Rockafellar–Uryasev CVaR MILP, Owen-scrambled Sobol QMC/CRN normals, EVPI fast-reject gate, multi-posture comparative ranking, CPM, QMC-PERT, RCPSP, box-budget projection, SFA, Gamma GLM, VaR/CVaR, Pareto frontier, Keeney–Raiffa $K$, and CUSUM drift.
  - `native/wheel_math/` (`libwheel_math`) — All 14 domain forecasting archetypes (sports ratings/scores, elections, macroecon, assets/barriers, weather, counts/deadlines), simplex coherence, proper scoring rules (Brier, Log Loss, CRPS), and market microstructure/odds sizing (fee curves, de-vigging, combinatorial coherence, Baker–McHale shrinkage, multi-outcome robust Kelly).
- **UI:** `ASP.NET Core MVC` Razor views/partials + **htmx 4** (`outerMorph`/`innerMorph`, `<hx-partial>`, explicit `:inherited`, `hx-status:*`, `Vary: HX-Request`) + **Bootstrap 5.3** styled from [PALETTE.md](PALETTE.md).
- **Data & Local Services:** **PostgreSQL 19** (`Npgsql`, embedded migrations `0001`–`0009`), **RustFS** S3-compatible object storage, and **SearXNG** local research search (`deploy/docker-compose.yml`).
- **Blueprint Source:** Business rules, SQL schemas, and domain workflows ported from `refs/enver` (and refined with [STORM.md](STORM.md) Slice 10 liquidity & markets-filter upgrades).

---

## 1. Completed Baseline (Phases 0 & 1)

- **Phase 0 — Native C++23 Parity (`Completed`):**
  - Promoted `native/engine` and `native/wheel_math`, closed `pm-odds` parity in `wheel_math/src/odds.cpp` (10/10 CTests) and CVaR MILP + EVPI + Sobol normals + posture ranking in `engine/src/risk/cvar_milp.cpp` (5/5 CTests).
  - Verified clean under Debug (`-Werror`) and ASan+UBSan sanitizer gates.
- **Phase 1 — `.NET 10` Skeleton, Interop & Host Shell (`Completed`):**
  - Created `Edgemont.slnx`, `global.json`, `Directory.Build.props` (`TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, `CS1591` XML docs), `Directory.Packages.props`, and `.editorconfig`.
  - Built `Edgemont.SharedKernel`, `Edgemont.Planning.Native` (`[DisableRuntimeMarshalling]` + `[LibraryImport]` + 64-byte-aligned `AlignedScratchBuffer`), `Edgemont.Persistence` (`SqlMigrationRunner` embedding PG 19 migrations `0001`–`0009` + `IArtifactObjectStore`), `Edgemont.Host` (MVC + htmx 4 + Bootstrap 5.3 + security headers), and 3 xUnit v3 test projects (14/14 passing, `dotnet format --verify-no-changes` clean).

---

## 2. Global Skill Governance, Testing & Mandatory Code Review Gate

### A. Always-Active Baseline Skills (Load Before Every Slice)

Every slice below MUST read and apply these baseline skills from `.agents/skills/`:

1. **C# / .NET Architecture & Quality:**
   - `.agents/skills/modern-csharp/SKILL.md` — idiomatic `.NET 10` / `C# 14` features without preview drift.
   - `.agents/skills/architecture/SKILL.md` — strict DDD Modular Monolith boundaries (`*.Contracts` only, zero cross-module implementation or SQL table coupling).
   - `.agents/skills/aspnet-core/SKILL.md` — MVC hosting, middleware, DI lifetimes, configuration, cancellation tokens, and error handling.
   - `.agents/skills/code-analysis/SKILL.md`, `.agents/skills/analyzer-config/SKILL.md`, `.agents/skills/format/SKILL.md` — keep `TreatWarningsAsErrors=true`, `CS1591` XML docs, and security analyzer rules at `error`.
2. **Hypermedia UI (Razor + htmx 4 + Bootstrap 5.3):**
   - `.agents/skills/htmx-core-requests-and-swapping/SKILL.md` — explicit `:inherited`/`:append`, `innerMorph`/`outerMorph`, `hx-disable` during flight, `hx-sync`.
   - `.agents/skills/htmx-multi-target-history-and-boosting/SKILL.md` — `<hx-partial>`, `hx-status:*`, `HX-*` headers, `Vary: HX-Request`.
   - `.agents/skills/htmx-security-debugging-and-migration/SKILL.md` — strict CSP, `hx-ignore` on untrusted subtrees, same-origin mode, CSRF headers.
3. **Testing & Pre-Completion Code Review (Mandatory on Every Slice):**
   - `.agents/skills/xunit/SKILL.md` & `.agents/skills/run-tests/SKILL.md` — xUnit v3 on Microsoft.Testing.Platform (`[Fact]`/`[Theory]`, `TestContext.Current.CancellationToken`).
   - `.agents/skills/test-anti-patterns/SKILL.md` — audit tests to prevent brittle mocks, timing flakiness, shared mutable state, or testing implementation details instead of invariants.
   - `.agents/skills/code-review/SKILL.md` — run a severity-tiered self-review of every slice before marking it complete (bugs, regressions, async/disposal safety, boundary drift, missing tests, plain-English UI copy hygiene, and XML/Razor/SQL documentation completeness).

### B. Non-Negotiable Plain-English UI Copy Rule

User-facing Razor views, partials, validation messages, and badges MUST **never** expose:
- Internal tech/service names (`Npgsql`, `PostgreSQL`, `RustFS`, `SearXNG`, `htmx`, `wheel_math`, `gravity_planner`).
- Raw mathematical/solver jargon (`CVaR`, `MILP`, `Sobol`, `RQMC`, `EVPI`, `Kelly`, `Baker-McHale`, `L-BFGS-B`, equation IDs `E00`–`E102`).
- Raw accounting jargon (`Debit` / `Credit` — use plain register labels: *Money In*, *Money Out*, *Available Cash*, *Protected Reserve*, *Locked in Trades*, *Fees*).

### C. Mandatory Slice Exit Gate (Zero Warnings, Zero Failures)

No slice is complete until **all** relevant commands pass cleanly and the `.agents/skills/code-review/SKILL.md` audit is completed:

```sh
# 1. Native C++23 gates (required whenever native/engine or native/wheel_math is touched)
(cd native/engine && cmake --preset dev-debug && cmake --build --preset dev-debug && ctest --preset dev-debug --output-on-failure)
(cd native/engine && cmake --preset dev-san && cmake --build --preset dev-san && ctest --preset dev-san --output-on-failure)
(cd native/wheel_math && cmake --preset debug && cmake --build --preset debug && ctest --preset debug --output-on-failure)
(cd native/wheel_math && cmake --preset asan-ubsan && cmake --build --preset asan-ubsan && ctest --preset asan-ubsan --output-on-failure)

# 2. .NET 10 Modular Monolith build, xUnit v3 tests, and formatting gate (required on every slice)
dotnet build Edgemont.slnx
dotnet test --solution Edgemont.slnx
dotnet format Edgemont.slnx --verify-no-changes
```

---

## 3. Sequential Implementation Phases & Vertical Slices

---

### Phase 2 — Core Accounting & Strategy Hub

#### Slice 2A — Double-Entry Trading Ledger (`src/Modules/Ledger/`)

**Goal & User-Visible Value:**
Deliver the GnuCash-inspired double-entry Trading Ledger (`Edgemont.Modules.Ledger.Contracts` + `Edgemont.Modules.Ledger`) so every Strategy's `Available Cash`, `Protected Reserve`, `Locked in Trades`, `Trading Gains`, `Trading Losses`, and `Trading & Venue Fees` are backed by zero-sum `BIGINT` minor-unit splits and cost-basis `PositionLot`s.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-data-types-and-json/SKILL.md` — map `0002_trading_ledger.sql` (`ledger_books`, `ledger_accounts`, `ledger_transactions`, `ledger_splits`, `ledger_lots`).
- `.agents/skills/postgresql-plpgsql-triggers-and-functions/SKILL.md` — rely on and verify the `DEFERRABLE INITIALLY DEFERRED` zero-sum constraint trigger on `ledger_splits` (`SUM(amount_minor) = 0`, `COUNT(*) >= 2`).
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` — lock affected `ledger_accounts` and `ledger_lots` in canonical `ORDER BY id ASC` with `FOR NO KEY UPDATE` to prevent deadlocks (`40P01`) and double-spend write skew.
- `.agents/skills/postgresql-queries-and-dml/SKILL.md` — compute hierarchical sub-account rollups via `WITH RECURSIVE` CTEs.
- `.agents/skills/auditing-aws-s3-bucket-permissions/SKILL.md` — archive immutable CSV/JSON ledger statement exports to private-by-default `IArtifactObjectStore` (RustFS).
- `.agents/skills/exploiting-race-condition-vulnerabilities/SKILL.md` & `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — write defensive concurrency and business-logic tests proving parallel purchases or partial lot sales cannot breach `Protected Reserve`, over-sell lot contracts, or commit unbalanced splits.

**Scope & Deliverables:**
1. **`Edgemont.Modules.Ledger.Contracts`:**
   - `ILedgerModule` port (`ProvisionBookAsync`, `GetStrategyBalancesAsync`, `CreateSubAccountAsync`, `RecordCapitalTransferAsync`, `RecordTradeOpenAsync`, `RecordTradeSaleAsync`, `StageSettlementAsync`, `ConfirmSettlementAsync`, `ExportStatementArchiveAsync`) and narrow DTOs (`StrategyBalancesDto`, `PositionLotDto`, `LedgerRegisterRowDto`).
2. **`Edgemont.Modules.Ledger`:**
   - Pure domain aggregates (`LedgerBook`, `LedgerAccount` with `SystemAccountRole` + user child sub-accounts, zero-sum `LedgerTransaction` + `LedgerSplit`, and `PositionLot` with exact proportional cost-basis retirement).
   - `InMemoryLedgerRepository` (for fast unit/HTTP tests) + `PostgresLedgerRepository` (Npgsql parameterized queries + `FOR NO KEY UPDATE` locking).
   - MVC + htmx 4 Ledger UI (`/strategies/{strategyId}/ledger`) with account tree, custom sub-account creation, deposit/withdrawal/reserve-transfer forms, and plain-English register columns.
3. **Tests & Code Review (`tests/Edgemont.Modules.Ledger.Tests/`):**
   - Domain unit tests proving unbalanced splits, currency mismatches, and lot over-sales are rejected.
   - Concurrency stress tests proving parallel `RecordTradeOpenAsync` calls cannot dip into `Protected Reserve`.
   - Plain-English copy audit verifying zero `Debit`/`Credit` tokens in rendered HTML.
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

#### Slice 2B — Multi-Category Strategy Hub (`src/Modules/Strategies/`)

**Goal & User-Visible Value:**
Deliver **Strategy** (`Edgemont.Modules.Strategies.Contracts` + `Edgemont.Modules.Strategies`) as the front door of Edgemont: users create a multi-category Strategy (categories, starting capital, protected reserve, financial goal, per-event max, risk posture, target date), automatically provisioning and funding its Slice 2A `LedgerBook`.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — map `0003_strategies.sql` (`strategies`, `strategy_categories`).
- `.agents/skills/testing-api-for-mass-assignment-vulnerability/SKILL.md` & `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — bind strictly typed request DTOs (never allow form tampering with derived balances or lifecycle states; enforce `startingBudget > reserve`, `financialGoal > startingBudget`, `maxPerEvent >= $1.00`).
- `.agents/skills/performing-csrf-attack-simulation/SKILL.md` & `.agents/skills/testing-for-xss-vulnerabilities/SKILL.md` — enforce ASP.NET Core antiforgery (`[ValidateAntiForgeryToken]` + htmx 4 `hx-headers:inherited`) and verify Razor HTML encoding on strategy names and notes.

**Scope & Deliverables:**
1. **`Edgemont.Modules.Strategies.Contracts`:**
   - `IStrategiesModule` read/write port and DTOs (`StrategySummaryDto`, `StrategyDetailDto`, `RiskPosture`, `StrategyStatus`).
2. **`Edgemont.Modules.Strategies`:**
   - `Strategy` Aggregate Root + goal-gap calculation combining targets with live `StrategyBalancesDto` from `ILedgerModule`.
   - Service orchestrating `Strategy` persistence + `ILedgerModule.ProvisionBookAsync` on creation, and explicit reserve transfers when editing `TargetReserve`.
   - MVC + htmx 4 views: `/strategies` (index grid), `/strategies/new` (multi-category form), and `/strategies/{strategyId}` (Strategy Command Center with tabs for **Goal Plan**, **Scoped Events**, **Active Trades**, **Ledger**, and **Settings**).
3. **Tests & Code Review (`tests/Edgemont.Modules.Strategies.Tests/`):**
   - Domain validation, reserve-increase guardrail, and MVC/htmx integration tests (CSRF rejection + XSS escaping + live Ledger provisioning).
   - Update `Edgemont.Architecture.Tests` to enforce `Strategies` references `Ledger.Contracts` only (never `Edgemont.Modules.Ledger`).
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

### Phase 3 — Market Discovery & Macro Goal Planner (Including `STORM.md` Slice 10)

#### Slice 3A — Scoped Market Event Ingestion, Venue Sync & Archetype Matching (`src/Modules/MarketEvents/`)

**Goal & User-Visible Value:**
Sync, classify, and inspect real-world Kalshi and Polymarket events scoped to a Strategy's categories and target deadline—with Slice 10's multi-category pagination, strict contract hygiene, basis-point quote precision, and top-of-book depth built in from day one.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/postgresql-data-types-and-json/SKILL.md`, `.agents/skills/postgresql-indexing-and-search/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — map `0004_market_events.sql` + `0009_market_liquidity_and_filter_telemetry.sql` (`jsonb` child markets, PG 19 `ON CONFLICT DO UPDATE RETURNING`, GIN/`tsvector` search, liquidity/expiration indexes).
- `.agents/skills/exploiting-server-side-request-forgery/SKILL.md` & `.agents/skills/performing-ssrf-vulnerability-exploitation/SKILL.md` — harden Kalshi & Polymarket `HttpClient` gateways with pinned HTTPS host allowlists, redirect refusal (`AllowAutoRedirect = false`), strict per-request timeouts, and bounded response body caps.
- `.agents/skills/auditing-aws-s3-bucket-permissions/SKILL.md` — archive raw synced venue JSON batches under `venue-sync/{venue}/{date}/{batchId}.json` in `IArtifactObjectStore`.

**Scope & Deliverables:**
1. **`Edgemont.Modules.MarketEvents.Contracts`:**
   - `IMarketEventsModule` port (`SyncForStrategyAsync`, `ListScopedEventsAsync`, `GetEventAsync`, `FetchOrderBookAsync`), `ArchetypeSlug` (exhaustive 14-variant enum), `MarketStatus` (strict mapping: never default `"initialized"`, `"unopened"`, `"determined"`, or `"disputed"` to `Open`), and `MarketEventDto` / `ChildMarketDto` (basis-point `ushort` quotes `0..10000`, `yes_ask_size_fp`, `volume_24h`, `open_interest`, `expected_expiration_time`, fee override/waiver fields).
2. **`Edgemont.Modules.MarketEvents`:**
   - Pure 14-archetype classifier + `IWheelMathEngine` pre-plan microstructure summary (overround, effective spread drag, coherence flag).
   - Hardened `KalshiVenueGateway` (deadline params + bounded cursor pagination, MVE/parlay & non-binary exclusion) + `PolymarketVenueGateway` (per-category tag fan-out for multi-category Strategies) + deterministic `FakeVenueGateway` for offline tests.
   - MVC + htmx 4 Strategy-scoped events browser & one-click sync partial (`/strategies/{strategyId}/events`).
3. **Tests & Code Review (`tests/Edgemont.Modules.MarketEvents.Tests/`):**
   - All 14 archetype classification tests, Slice 10 contract hygiene tests (`"initialized"`, MVE parlays, `expected_expiration_time` vs dispute-buffer `close_time`), SSRF/redirect/timeout/malformed-JSON tests, and multi-category sync deduplication tests.
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

#### Slice 3B — Macro Strategy Goal Planner (`src/Modules/Planning/` Powered by `native/engine`)

**Goal & User-Visible Value:**
From any Strategy, click **"Build Goal Plan"**. The transparent Markets Filter screens and scores candidates direction-neutrally (reporting exact `FilterFunnelCounts` on empty/narrow results), then invokes `IPlanningMathEngine` (`libgravity_planner` CVaR MILP + Sobol normals + EVPI priority gate + 3-posture ranking) to select the best shortlist of events and assign per-event dollar budget envelopes—requiring explicit user agreement before transitioning from recommendation to active checklist.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/cpp-universal-plan-architecture-mpc-and-adaptation/SKILL.md`, `.agents/skills/cpp-linear-integer-and-stochastic-optimization/SKILL.md`, `.agents/skills/cpp-probabilistic-forecasting-choice-and-qmc/SKILL.md`, and `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md` (if any native engine tuning is needed).
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` — map `0005_strategy_plans.sql` (`strategy_plans` with `UNIQUE (strategy_id) WHERE status = 'active'`, append-only `strategy_plan_revisions`, `strategy_plan_picks` forbidding duplicate `market_event_id` or `normalized_event_ticker`).
- `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — verify unapproved recommendations cannot execute, `Protected Reserve` is never allocated, and `sum(B_k) <= available_cash`, `B_k <= max_per_event`.

**Scope & Deliverables:**
1. **`Edgemont.Modules.Planning.Contracts`:**
   - `IPlanningModule` (`BuildGoalPlanAsync`, `ApprovePlanAsync`, `GetActivePlanAsync`, `MarkPickEnteredAsync`, `ReleaseSkippedPickAsync`), `FilterFunnelCountsDto`, `StrategyPlanDto`, `PlanPickDto`.
2. **`Edgemont.Modules.Planning`:**
   - Pre-processing deduplication by `MarketEventId` and normalized `EventTicker` + multi-stage Markets Filter (`FilterFunnelCounts`) + direction-neutral liquidity & zero-slippage depth scoring (`ask * ask_size >= min(max_per_event, available_cash)`).
   - Solver bridge invoking `IPlanningMathEngine` (`GenerateSobolNormals`, `SolveCvarMilp`, `EvaluateEvpiGate`, `RankPostures`) offloaded via `Task.Run` so ASP.NET Core I/O threads never stall.
   - Honest goal-feasibility advisory + 3 posture comparison cards (*Cautious Reserve-First*, *Balanced Goal Path*, *Active Pace*) + explicit **"Agree & Start Plan"** approval gate.
   - MVC + htmx 4 Goal Plan views (`/strategies/{strategyId}/plan`) including the plain-English **Filter Summary Card** with direct links to **Refresh Events** or **Edit Strategy Categories & Target Date**.
3. **Tests & Code Review (`tests/Edgemont.Modules.Planning.Tests/`):**
   - Property/invariant tests for deduplication, budget/per-event/category/series caps, post-deadline exclusion, zero-slippage depth scoring, approval firewall, and Filter Summary empty-state rendering.
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

### Phase 4 — Guided Playbooks, Grounded Research & Closed-Loop Settlements

#### Slice 4A — Guided Event Playbooks & Envelope-Bounded Option Sizing (`src/Modules/Playbooks/`)

**Goal & User-Visible Value:**
Users open any picked event in their approved Plan to run its **Guided Playbook**. All 14 plain-English Playbooks invoke `IWheelMathEngine` (`libwheel_math` forecasting models + odds microstructure/Kelly sizing) to produce calibrated probabilities, strip fees/overround, size whole-contract stakes strictly within the pick's Plan envelope $E_k$, check top-of-book vs. on-demand orderbook slippage, and either **Confirm Trade** (opening a `PositionLot` in `Ledger`) or **Skip & Rebalance Plan**.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md` & `.agents/skills/cpp-code-review/SKILL.md` — expand `WheelMathNativeMethods.cs` & `WheelMathEngine.cs` to bind all remaining `wheel_math` C ABI functions needed by the 14 archetypes (`sports_ratings`, `sports_scores`, `elections`, `macro`, `assets`, `weather_counts`, `coherence`).
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-data-types-and-json/SKILL.md` — map `0006_playbook_forecasts.sql`.
- `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — prove no trade confirmation can exceed `min(pick_remaining_envelope, available_cash, max_per_event)` and ROI is always calculated against all-in invested capital (`principal + entry_fee`).

**Scope & Deliverables:**
1. **`Edgemont.Planning.Native` Expansion:** Bind remaining `wheel_math` archetype functions via `[LibraryImport]` + add xUnit v3 ABI tests in `Edgemont.Planning.Native.Tests`.
2. **`Edgemont.Modules.Playbooks.Contracts` & `Edgemont.Modules.Playbooks`:**
   - All 14 plain-English Playbook specifications & calculation engine.
   - Plan-envelope whole-contract sizer (`Baker-McHale` / `Multi-Outcome Kelly` scaled by `RiskPosture`) + top-of-book vs. on-demand `/orderbook` VWAP slippage check.
   - One-click **Confirm Trade** → `ILedgerModule.RecordTradeOpenAsync` + `IPlanningModule.MarkPickEnteredAsync`, and **Skip & Rebalance** → `IPlanningModule.ReleaseSkippedPickAsync`.
   - Interactive htmx 4 Playbook workspace (`/strategies/{strategyId}/picks/{pickId}/playbook`) using `innerMorph` live recalculation and envelope usage meter.
3. **Tests & Code Review (`tests/Edgemont.Modules.Playbooks.Tests/`):**
   - All 14 archetype simplex/fee/envelope tests, orderbook slippage tests, and end-to-end Confirm Trade + Skip & Rebalance integration tests.
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

#### Slice 4B — Grounded Playbook Research & File/Note Imports (`src/Modules/Research/`)

**Goal & User-Visible Value:**
Equip every Playbook step with fast local web search (`SearXNG`), live structured public data autofill, and pasted/uploaded notes or CSVs archived safely in `RustFS` (`IArtifactObjectStore`).

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/performing-directory-traversal-testing/SKILL.md` — sanitize multipart uploads, enforce strict size/content-type caps, strip client path components, and store under UUID-keyed object keys.
- `.agents/skills/exploiting-server-side-request-forgery/SKILL.md`, `.agents/skills/performing-ssrf-vulnerability-exploitation/SKILL.md` & `.agents/skills/testing-for-xss-vulnerabilities/SKILL.md` — restrict outbound search/feed URLs to configured endpoints, validate citation links strictly to `http://`/`https://` (blocking `javascript:`, `data:`, `file:`), and wrap external snippets in Razor-escaped `hx-ignore` containers.
- `.agents/skills/postgresql-data-types-and-json/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — map `0007_research_briefs.sql` with atomic `ON CONFLICT DO UPDATE`.

**Scope & Deliverables:**
1. **`Edgemont.Modules.Research.Contracts` & `Edgemont.Modules.Research`:**
   - `ISearchGateway` (`SearxngSearchGateway` + graceful offline fallback), `ILiveFeedGateway`, and `Multipart` note/file import archived to `IArtifactObjectStore`.
   - htmx 4 Playbook step assistants (**Look Up Current Data**, **Auto-Fill Latest Numbers**, **Import Notes or File**).
2. **Tests & Code Review (`tests/Edgemont.Modules.Research.Tests/`):**
   - Offline/timeout fallback tests, XSS/malicious URL (`javascript:alert(1)`) sanitization tests, path-traversal upload tests, and `IArtifactObjectStore` round-trip tests.
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

#### Slice 4C — Early Sales, Event-Deadline Settlements, Track Record & Closed-Loop Goal Updates (`src/Modules/Settlements/`)

**Goal & User-Visible Value:**
Complete the trade lifecycle: record confirmed partial/full early sales, detect and idempotently settle resolved events at deadline, score Playbook forecast accuracy (`0..=100` via `IWheelMathEngine.ComputeBinaryBrierScore`), automatically mark Strategies `Goal Reached` when verified Ledger equity meets `financial_goal`, and feed unlocked cash back into Plan revisions.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — map `0008_settlement_events.sql` enforcing idempotent settlement keys (`UNIQUE (lot_id, settlement_event_key)` + `FOR NO KEY UPDATE`).
- `.agents/skills/exploiting-race-condition-vulnerabilities/SKILL.md` & `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — test partial-sale + deadline-settlement interleavings and concurrent settlement refreshes to prove exact cent conservation and zero double-crediting.

**Scope & Deliverables:**
1. **`Edgemont.Modules.Settlements.Contracts` & `Edgemont.Modules.Settlements`:**
   - Early sale workflow retiring exact proportional cost basis in `ILedgerModule`.
   - Deadline scanner & idempotent settlement confirmation posting + Track Record scoring (`Spot on`, `Beat the market`, `Close call`, `Missed`) + automatic Strategy `Goal Reached` transition.
   - MVC + htmx 4 active-trades drawer, early-sale form, settlement confirmation banner, and Track Record page.
2. **Tests & Code Review (`tests/Edgemont.Modules.Settlements.Tests/`):**
   - Multi-step lot accounting permutation tests (open → partial sale → partial sale → deadline win/loss == exact `0` trial balance) + concurrent double-settlement race tests.
   - Full `.agents/skills/code-review/SKILL.md` + `.agents/skills/test-anti-patterns/SKILL.md` review pass.

---

### Phase 5 — Unified Workspace Dashboard, Performance & Production Hardening

#### Slice 5A — Unified Workspace Home (`src/Edgemont.Host/`) & Full-Stack Verification Audit

**Goal & User-Visible Value:**
Upgrade `Edgemont.Host` Workspace Home into a cohesive real-time dashboard uniting active Strategies & Goal Pace, Next Action Queue (prioritized picks, live price drift, pending settlements), and Skill vs. Dollar P&L analytics—followed by a full database performance, architecture, security, and end-to-end verification audit.

**Slice-Specific Skills to Load:**
- *Always-Active Baseline Skills (§2.A)*, plus:
- `.agents/skills/postgresql-query-planning-and-performance/SKILL.md` & `.agents/skills/postgresql-monitoring-and-troubleshooting/SKILL.md` — audit dashboard rollup queries with `EXPLAIN (ANALYZE, BUFFERS)` on PostgreSQL 19 (zero N+1 loops).
- `.agents/skills/netarchtest/SKILL.md` (or reflection rules in `Edgemont.Architecture.Tests`) — enforce compiler + test-time module isolation across all 7 bounded contexts.
- `.agents/skills/performing-security-headers-audit/SKILL.md`, `.agents/skills/performing-clickjacking-attack-test/SKILL.md`, `.agents/skills/testing-cors-misconfiguration/SKILL.md` & `.agents/skills/testing-for-sensitive-data-exposure/SKILL.md` — verify hardened headers, error redaction, and zero leaked stack traces/DB details across all routes.
- `.agents/skills/coverlet/SKILL.md` & `.agents/skills/coverage-analysis/SKILL.md` — verify domain and interop coverage before sign-off.

**Scope & Deliverables:**
1. **Workspace Home Dashboard (`src/Edgemont.Host/`):** Live navigation (`Dashboard`, `Strategies`, `Active Plans`, `Scoped Events`, `Track Record`, `Ledger`), Goal Pace cards, Next Action Queue, and Skill vs. Results breakdown.
2. **End-to-End Journey & Architecture Suite (`tests/Edgemont.Architecture.Tests/`):**
   - Automated HTML copy-hygiene sweep across every MVC route and htmx partial asserting zero forbidden jargon tokens.
   - Full end-to-end closed-loop test: `Create Multi-Category Strategy` → `Verify Seeded Ledger & Protected Reserve` → `Sync Scoped Events` → `Generate & Approve Goal Plan` → `Run Playbook Inside Pick Envelope` → `Confirm Trade Opening Lot` → `Record Partial Early Sale` → `Settle Remaining Lot at Deadline` → `Verify Goal Progress & Ledger Trial Balance == 0`.
   - Final `.agents/skills/code-review/SKILL.md` sign-off and full C++ + `.NET 10` exit gate (§2.C).

---

## 4. Module Dependency & Ownership Matrix

Every module may reference **only** `Edgemont.SharedKernel`, `Edgemont.Planning.Native` (where needed), `Edgemont.Persistence` (in its persistence adapter), and sibling `*.Contracts` assemblies—**never** sibling implementation assemblies or cross-module SQL tables.

| Phase / Slice | Module / Project | Allowed Cross-Module `.Contracts` Dependencies | Owned PG 19 Migrations / Storage |
| :--- | :--- | :--- | :--- |
| **Phase 0–1** | `native/engine`, `native/wheel_math`, `SharedKernel`, `Planning.Native`, `Persistence`, `Host` | *(Foundation)* | `0001_shared_extensions_and_types.sql`, `IArtifactObjectStore` |
| **Slice 2A** | `Modules/Ledger` | None | `0002_trading_ledger.sql` (`ledger_*` + deferred zero-sum trigger), statement archives |
| **Slice 2B** | `Modules/Strategies` | `Ledger.Contracts` | `0003_strategies.sql` (`strategies`, `strategy_categories`) |
| **Slice 3A** | `Modules/MarketEvents` | `Strategies.Contracts` | `0004_market_events.sql`, `0009_market_liquidity_and_filter_telemetry.sql`, `venue-sync/` archives |
| **Slice 3B** | `Modules/Planning` | `Strategies.Contracts`, `Ledger.Contracts`, `MarketEvents.Contracts` | `0005_strategy_plans.sql` (`strategy_plans`, `strategy_plan_revisions`, `strategy_plan_picks`) |
| **Slice 4A** | `Modules/Playbooks` | `Strategies.Contracts`, `Planning.Contracts`, `Ledger.Contracts`, `MarketEvents.Contracts` | `0006_playbook_forecasts.sql` (`playbook_forecasts`) |
| **Slice 4B** | `Modules/Research` | `MarketEvents.Contracts`, `Playbooks.Contracts` | `0007_research_briefs.sql` (`research_briefs`), `research-imports/` archives |
| **Slice 4C** | `Modules/Settlements` | `Strategies.Contracts`, `Planning.Contracts`, `Playbooks.Contracts`, `Ledger.Contracts`, `MarketEvents.Contracts` | `0008_settlement_events.sql` (`settlement_events`) |
| **Slice 5A** | `Edgemont.Host` (Workspace Home) | Read-only `*.Contracts` across all modules | Security headers, PG 19 `EXPLAIN` index audit, full E2E & copy-hygiene suite |
