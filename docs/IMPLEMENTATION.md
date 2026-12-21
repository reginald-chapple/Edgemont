# Enver Implementation Roadmap — Sequential Vertical Slices

Enver is a **Strategy-centered**, pure-Rust decision, planning, forecasting, and trade-accounting application built on **Topcoat `0.12` (Rust Edition 2024)**, **Feature-First Hexagonal Architecture & Tactical DDD**, **Tailwind CSS v4** ([docs/PALETTE.md](PALETTE.md)), **Lucide** icons, **PostgreSQL 19** (`sqlx 0.8`), **RustFS** S3-compatible object storage, **SearXNG** local research search, and four `#![forbid(unsafe_code)]` workspace math crates (`crates/universal-planner`, `crates/pm-core`, `crates/pm-models`, `crates/pm-odds`).

---

## 1. Product Vision & Four-Pillar Closed Loop

The **Strategy** is the center point and front door of the application. Users do not wander an unguided catalog of raw events or manage fragile floating-point budgets. Instead, creating a **multi-category Strategy** unlocks scoped market events, portfolio planning, guided Playbooks, and a double-entry trading ledger that feeds realized results right back into the plan.

```mermaid
flowchart LR
    S["1. Strategy Hub<br/>(Multi-Category, Goal, Deadline,<br/>Budget, Reserve, Risk Posture)"]
    P["2. Macro Goal Plan<br/>(universal-planner:<br/>Event Picks + Budget Envelopes)"]
    PB["3. Event Playbooks<br/>(pm-core / pm-models / pm-odds:<br/>Forecasts + Option Sizing in Envelope)"]
    L["4. Double-Entry Trading Ledger<br/>(GnuCash-Inspired Accounts, Lots,<br/>Early Sales & Deadline Settlements)"]

    S -->|"Initiate Plan"| P
    P -->|"User Approves Picks"| PB
    PB -->|"Skip Pick & Release Envelope"| P
    PB -->|"Confirm Purchase (Open Lot)"| L
    L -->|"Early Sale / Deadline Settlement<br/>(ObservedTelemetry + Exact Balances)"| S
    L -->|"Trigger Revision"| P
```

### Core Division of Responsibility

1. **Strategy (`src/strategies/`) — The Hub:** Defines the user's selected categories (`Sports`, `Elections & Politics`, `Macro & Policy`, `Assets & Crypto`, `Weather & Climate`, `Counts & Milestones`), starting capital, protected reserve floor, target financial goal, maximum budget per event, risk posture (`Conservative`, `Moderate`, `Aggressive`), and target deadline date.
2. **Macro Goal Plan (`src/planning/` + `crates/universal-planner`) — Event Selection & Budget Division:** Analyzes candidate events matching the Strategy's categories and deadline, selects the best shortlist of events to pursue, and divides deployable capital into **per-event budget envelopes** while keeping the protected reserve untouched. **The Plan never picks directional options (`Yes`/`No`)**; it selects *which events* to pursue and *how much budget* each event receives, advancing from `SolverRecommendation` to `ApprovedDecision` only when the user agrees to the plan.
3. **Guided Playbooks (`src/playbooks/` + `crates/pm-core`, `crates/pm-models`, `crates/pm-odds`) — Micro Forecasting & Option Sizing:** The user clicks through each picked event in their approved Plan to open its Playbook, optionally assisted by local grounded research (`src/research/`). `pm-models` converts plain-English domain answers into calibrated outcome probabilities; `pm-odds` strips exchange margin/fees and sizes specific option stakes (`Buy Yes`, `Buy No`, bracket split, or `Skip`) **strictly within that pick's Plan-assigned budget envelope**.
4. **Double-Entry Trading Ledger (`src/ledger/`, modeled on `refs/gnucash`) — Verified Accounting & Closed-Loop Telemetry:** Tracks all Strategy money using exact 64-bit integer minor units (`src/shared/money.rs`) across pre-defined accounts (`Available Cash`, `Protected Reserve`, `Open Positions`, `Deposits`, `Withdrawals`, `Trading Gains`, `Trading Losses`, `Trading & Venue Fees`) plus user-added sub-accounts. Records opening position lockups (`PositionLot`), partial/full confirmed early sales, and event-deadline settlements—feeding exact balances and `ObservedTelemetry` back into Strategy progress and Plan revisions.

---

## 2. Explicit Scope & Non-Negotiable Architecture Rules

- **No Authentication Required Right Now:** Multi-user login, sessions, passkeys, and OAuth2 are **out of scope** for these slices. Enver runs as a single-operator local workspace (`WORKSPACE_APPROVER_ID = 1` for `Plan::approve_recommendation`). Every Topcoat `#[shard]` and `#[procedure]` still enforces strict domain Value Object input validation and Topcoat `OriginPolicy` mutation checks at `adapters/http.rs`.
- **Infrastructure (`docker-compose.yml` Is Ready As-Is):**
  - `postgres` (`postgres:19-alpine` on `127.0.0.1:5432`) — relational, constraint, and `jsonb` persistence via `sqlx 0.8`.
  - `rustfs` (`rustfs/rustfs` on `127.0.0.1:9000`, console `9001`) — S3-compatible object storage for raw venue sync snapshots, uploaded Playbook data/notes, and immutable ledger statement exports.
  - `searxng` (`searxng/searxng` on `127.0.0.1:8888`) — local search backend for grounded Playbook research briefs.
- **Exact Minor-Unit Money Everywhere:** Every persisted and domain monetary value uses `enver::shared::money::Money` (`i64` minor units + ISO-4217 `Currency` / PostgreSQL `BIGINT`). Conversion to `f64` (`universal_planner::plan::Real`) is confined strictly inside mathematical solver bridges and rounded/audited back to exact minor units at the bridge boundary.
- **Strict Feature-First Hexagonal Isolation:** Inside every `src/<feature>/`, `domain`, `ports`, `service`, and `adapters` remain private (`mod ...;`). Cross-feature calls happen exclusively through public feature service traits/handles wired once in `src/lib.rs` (`AppServices`) — never by importing another feature's `adapters/db.rs` or querying another feature's tables directly.
- **Zero Technical Jargon in User-Facing Copy:** Per [AGENTS.md](../AGENTS.md) §3.4, Topcoat views, labels, notices, validation messages, and CLI output must **never** expose crate/framework/service names (`topcoat`, `sqlx`, `universal-planner`, `pm-core`, `pm-models`, `pm-odds`, `PostgreSQL`, `RustFS`, `SearXNG`), equation IDs (`E00`–`E102`), raw statistical/solver terms (`CVaR`, `MILP`, `Sobol`, `RQMC`, `EVPI`, `Kelly`, `Baker-McHale`, `L-BFGS-B`), or raw accounting jargon (`Debit` / `Credit` — use plain register labels such as *Money In*, *Money Out*, *Locked in Trades*, *Protected Reserve*, and *Fees*).

---

## 3. Global Skill Governance & Per-Slice Verification Gate

### A. Always-Active Baseline Skills (Load on Every Slice)

Every slice below inherits and must obey these eight baseline skills from `.agents/skills/`:

1. **Architecture & Domain Modeling:**
   - `.agents/skills/rust-hexagonal-feature-ddd/SKILL.md` — private `domain`/`ports`/`service`/`adapters` modules, RPITIT `+ Send` ports, pure Value Objects & Aggregate Roots with `rehydrate()`, Composition Root wiring, and in-memory + DB two-tier tests.
   - `.agents/skills/rust-edition-2024-idioms-and-style/SKILL.md` — Rust 2024 drop scopes, RPIT capture rules, let-chains, `as_`/`to_`/`into_` naming, and zero `static mut`.
   - `.agents/skills/rust-types-patterns-and-control-flow/SKILL.md` — state-machine enums over boolean flags, `#[repr(transparent)]` newtypes, checked/saturating integer math (critical for `Money` minor units!), `total_cmp` on floats, and `TryFrom` over lossy `as` casts.
   - `.agents/skills/rust-error-handling-panics-and-diagnostics/SKILL.md` — typed `core::error::Error` domain/port enums, `#[must_use]`, and zero `.unwrap()` / `.expect()` / panicking slice indexing in production paths.
   - `.agents/skills/rust-documentation-rustdoc-and-explanation/SKILL.md` — mandatory `//!` module narratives, `///` item contracts (`# Errors`, `# Panics`, `# Cancel Safety`, `# Examples`), and inline `// WHY:` / `// INVARIANT:` rationale comments.
2. **Verification, Hardening & Pre-Merge Review:**
   - `.agents/skills/rust-verification-clippy-miri-and-sanitizers/SKILL.md` — mechanical compile, lint, rustdoc, doctest, and debug/release verification ladder.
   - `.agents/skills/rust-secure-coding-supply-chain-and-hardening/SKILL.md` — timeout/size bounds, overflow checks, traversal/SSRF/SQLi defenses, and dependency hygiene.
   - `.agents/skills/rust-code-review/SKILL.md` — severity-tiered self-audit of async cancellation safety, lock discipline, lossy casts, and documentation completeness before marking a slice done.

### B. Explicitly Excluded Skills (Do Not Apply)

- **Deferred Auth Skills:** `rust-authn-sessions-passkeys-and-oauth2`, `rust-tokens-paseto-biscuit-jwt-and-authz`, `auth-and-authorization`, `implementing-jwt-signing-and-verification`, `testing-jwt-token-security`, and `testing-oauth2-implementation-flaws` are deferred until multi-user authentication is scheduled.
- **Legacy Reference-Only Framework Skills:** `writing-laravel-rust-apps`, `testing-laravel-rust-apps`, `upgrading-laravel-rust`, `database-and-models`, `validation-and-input`, `queues-and-workflows`, `inertia-frontend`, and `htmx-*` correspond to the legacy `refs/web` codebase. Never use them to write Enver code; always consult `refs/topcoat/llms.txt` and `refs/topcoat/docs/` for Topcoat `0.12` patterns.

### C. Mandatory Slice Exit Gate

No slice is complete until all five commands pass with zero warnings:

```sh
cargo fmt --all -- --check
cargo clippy --all-targets -- -D warnings -D clippy::unwrap_used -D clippy::indexing_slicing
cargo clippy --workspace --all-targets -- -D warnings
cargo test --workspace --all-targets
cargo test --workspace --doc
RUSTDOCFLAGS="-D warnings" cargo doc --workspace --no-deps
```

---

## 4. Sequential Implementation Slices

### Baseline (Already Implemented)

- **Workspace & Shell:** `src/main.rs`, `src/lib.rs` (`AppServices`, `build_router`), `src/shared/money.rs` (`Money`, `Currency`), `src/shared/ui/` (Topcoat `root_layout`, collapsible icon rail/sidenav, light/dark theme cookie toggle, `styles.css` + [docs/PALETTE.md](PALETTE.md) tokens), and `src/workspace_home/` (template hexagonal feature slice + `tests/workspace_home.rs`).
- **Math Crates Present in `crates/`:** `crates/universal-planner` (currently in workspace) plus `crates/pm-core`, `crates/pm-models`, and `crates/pm-odds` (ready to join the workspace in Slice 1).

---

### Slice 1 — Workspace Math Crates, Database Bootstrap & Shared Kernel (`crates/pm-*` + `src/shared/`)

#### Goal & User-Visible Value
Unify all four pure-Rust math engines (`universal-planner`, `pm-core`, `pm-models`, `pm-odds`) under the single Edition 2024 Cargo workspace, wire automatic/CLI `sqlx` PostgreSQL 19 migration execution and `rustfs` S3 bucket health/object storage primitives, and define the shared domain identifiers and category taxonomy used across all bounded contexts.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-cargo-workspaces-features-and-targets/SKILL.md` — configure virtual/root workspace `resolver = "3"`, shared `[workspace.package]` & `[workspace.lints]`, additive feature flags, and `[profile.dev.package.{universal-planner,pm-core,pm-models,pm-odds}] opt-level = 2` so numerical kernels stay sub-millisecond in dev/test runs.
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-data-types-and-json/SKILL.md` — establish migration conventions (`migrations/0001_shared_extensions_and_types.sql`), `uuidv7()` primary keys, `timestamptz` UTC timestamps, `BIGINT` minor units, and explicit schema/search-path hygiene.
- `.agents/skills/rust-strings-formatting-io-and-fs/SKILL.md` — validate S3 object keys (rejecting `..`, leading `/`, control chars, and oversized payloads) for the shared `ObjectStore` port targeting `rustfs`.
- `.agents/skills/auditing-aws-s3-bucket-permissions/SKILL.md` — ensure the `rustfs` bucket adapter creates private-by-default buckets (no anonymous public ACLs or wildcard bucket policies) and enforces strict content-type and byte-size limits.

#### Scope & Deliverables
1. **Workspace `Cargo.toml` Expansion:**
   - Add `"crates/pm-core"`, `"crates/pm-models"`, and `"crates/pm-odds"` to `[workspace].members`.
   - Verify all four math crates pass strict workspace clippy, unit tests, and rustdoc with zero web/DB dependencies.
2. **Shared Domain Kernel (`src/shared/`):**
   - `src/shared/ids.rs` — `#[repr(transparent)]` UUIDv7 newtypes: `StrategyId`, `MarketEventId`, `PlanId`, `PlanPickId`, `ForecastId`, `AccountId`, `TransactionId`, `LotId`.
   - `src/shared/category.rs` — exhaustive `DomainCategory` enum (`Sports`, `Elections`, `Macroecon`, `Assets`, `Weather`, `Counts`) with plain-English display labels, venue category mapping helpers, and deterministic ordering (`Ord`).
   - `src/shared/storage.rs` — small outbound `ArtifactObjectStore` port (`put_bytes`, `get_bytes`, `head`) with an `InMemoryArtifactStore` adapter for unit/HTTP tests and a `RustFsS3Store` adapter targeting `RUSTFS_ENDPOINT` (`http://127.0.0.1:9000`).
3. **Migration Runner Bootstrap (`migrations/` & `src/main.rs`):**
   - Run `sqlx::migrate!("./migrations")` on startup when `DATABASE_URL` connects (and inside `#[sqlx::test]` integration tests).

#### Exit Criteria
- All 4 math crates compile, test, and document cleanly in one workspace; `#[sqlx::test]` connects to `g-postgres` (PG 19) and runs `0001`; `InMemoryArtifactStore` and `RustFsS3Store` key-sanitization unit tests pass.

---

### Slice 2 — Double-Entry Trading Ledger Foundation (`src/ledger/`, Modeled on `refs/gnucash`)

#### Goal & User-Visible Value
Build the GnuCash-inspired double-entry Trading Ledger bounded context **first**, so that when Strategies are created in Slice 3, every Strategy's `Available Cash`, `Protected Reserve`, `Locked in Trades` (`Open Positions`), `Trading Gains`, `Trading Losses`, and `Trading & Venue Fees` are backed by balanced, auditable `BIGINT` journal splits and cost-basis lots rather than mutable floating-point columns.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-design-patterns-and-ddd-architecture/SKILL.md` — design `LedgerBook`, hierarchical `Account`, zero-sum `LedgerTransaction` + `Split`, and `PositionLot` Aggregate Roots with multi-entity transactional `UnitOfWork` boundaries and `rehydrate()` validation.
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-data-types-and-json/SKILL.md` — model `ledger_accounts`, `ledger_transactions`, `ledger_splits`, and `ledger_lots` using `uuidv7()`, `BIGINT` signed minor units, `TEXT` ISO-4217 currency codes, and `CHECK` constraints (`amount_minor <> 0`, `contracts_remaining >= 0`).
- `.agents/skills/postgresql-plpgsql-triggers-and-functions/SKILL.md` — enforce database-level zero-sum double-entry integrity via a `DEFERRABLE INITIALLY DEFERRED` constraint trigger on `ledger_splits` asserting `SUM(amount_minor) = 0` and `COUNT(*) >= 2` for every `transaction_id` at `COMMIT` (improving directly on `refs/gnucash/libgnucash/engine/Transaction.h`, which relied on post-hoc `Scrub.h` repairs).
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` — lock affected `ledger_accounts` and `ledger_lots` in canonical `ORDER BY id ASC` with `FOR NO KEY UPDATE` (or `SERIALIZABLE` with `40001` retry) to prevent deadlocks (`40P01`) and double-spend write skew.
- `.agents/skills/postgresql-queries-and-dml/SKILL.md` — compute hierarchical account rollups (`Account` balance = own splits + descendant sub-accounts, matching `refs/gnucash/libgnucash/engine/Account.h`) via `WITH RECURSIVE` CTEs.
- `.agents/skills/exploiting-race-condition-vulnerabilities/SKILL.md` & `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — write defensive concurrency and business-logic tests proving two parallel purchases or partial lot sales cannot dip into `Protected Reserve`, over-sell remaining lot contracts, or commit an unbalanced split set.

#### Domain & Accounting Design (`refs/gnucash` Mapping)
1. **Pre-Defined System Account Chart + User Sub-Accounts (`Account.h`):**
   - Each Strategy owns an isolated `LedgerBook` seeded automatically with locked `SystemAccountRole` parent accounts:
     - **Assets:** `Available Cash`, `Protected Reserve`, `Open Positions`
     - **Equity:** `Deposits`, `Withdrawals`
     - **Income:** `Trading Gains`
     - **Expenses:** `Trading Losses`, `Trading & Venue Fees`
   - Users can create custom child accounts under any parent (e.g., `Available Cash -> Kalshi`, `Available Cash -> Polymarket`, `Trading Gains -> Macro & Policy`, `Expenses -> Research Tools`), and parent balances automatically include all child splits.
2. **Zero-Sum Transactions, Reconciliation & Reversals (`Transaction.h`, `Split.h`):**
   - `LedgerTransaction::new(...)` rejects any split list where `splits.len() < 2`, currencies mismatch, or `splits.iter().map(|s| s.signed_minor()).try_fold(0_i64, i64::checked_add) != Some(0)`.
   - Split status supports `Pending` (for staged deadline settlements awaiting user review), `Cleared`, `Reconciled`, and `Voided` (posted transactions are immutable; corrections post an explicit reversing transaction).
3. **Contract Cost-Basis Lots (`gnc-lot.h`):**
   - `PositionLot` tracks `(lot_id, strategy_id, market_event_id, option_ticker, side, contracts_opened, contracts_remaining, unit_cost_minor, remaining_cost_basis_minor, opened_tx_id)` so partial early sales and final deadline settlements retire exact proportional cost basis without penny drift.
4. **Public Collaborator Port (`src/ledger/mod.rs`):**
   - Exposes `LedgerHandle` implementing `LedgerService`: `provision_book`, `get_strategy_balances` (returning exact `Available Cash`, `Protected Reserve`, `Locked in Trades`, `Net Realized P&L`, `Total Fees`), `create_sub_account`, `record_capital_transfer` (deposit/withdrawal/reserve move), `record_trade_open`, `record_trade_sale`, `stage_settlement`, `confirm_settlement`, and `export_statement_archive` (writes immutable CSV/JSON snapshot to `rustfs` via `ArtifactObjectStore`).
5. **Topcoat UI (`src/ledger/adapters/http.rs`):**
   - Strategy Ledger page & account-tree shard (`/strategies/{strategy_id}/ledger`), custom sub-account form, manual deposit/withdrawal/reserve-transfer form, and plain-English register columns (*Date*, *Description*, *Account*, *Money In*, *Money Out*, *Status*, *Balance* — zero `Debit`/`Credit` jargon).

#### Exit Criteria
- Domain tests prove unbalanced splits, currency mismatches, and lot over-sales are unrepresentable; `#[sqlx::test]` verifies the PostgreSQL 19 deferred constraint trigger rejects raw unbalanced SQL inserts and parallel `record_trade_open` calls serialize safely without breaching `Protected Reserve`.

---

### Slice 3 — Multi-Category Strategy Hub (`src/strategies/`)

#### Goal & User-Visible Value
Deliver **Strategy** as the central workspace hub. A user creates a multi-category Strategy specifying their categories of interest, starting budget, protected reserve floor, target financial goal, per-event max budget, risk posture, and target deadline—automatically provisioning and funding its Slice 2 `LedgerBook` and unlocking the Strategy detail dashboard from which Plans, Events, Playbooks, and the Ledger are accessed.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-gof-creational-and-structural-patterns/SKILL.md` — validated `StrategyDraft` builder / factory methods constructing a valid `Strategy` Aggregate Root (`starting_budget > reserve_amount`, `financial_goal > starting_budget`, `max_per_event >= $1.00`, non-empty deduplicated `categories`).
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md`, `.agents/skills/postgresql-data-types-and-json/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — `migrations/0003_strategies.sql` storing `strategies` (`uuidv7()`, `BIGINT` minor-unit goal/reserveTarget/max_per_event, `TEXT[]` or normalized `strategy_categories` join table with `CHECK` constraints, `DATE` `target_date`, lifecycle `status` enum `active | paused | goal_reached | archived`).
- `.agents/skills/testing-api-for-mass-assignment-vulnerability/SKILL.md` & `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — ensure HTTP form DTOs never allow arbitrary mutation of derived ledger balances or status flags, and enforce reserve/goal invariants when editing strategy parameters.
- `.agents/skills/performing-csrf-attack-simulation/SKILL.md` & `.agents/skills/testing-for-xss-vulnerabilities/SKILL.md` — verify Topcoat `OriginPolicy` blocks cross-origin `POST` mutations and all user-entered `name` / `domain_notes` render strictly escaped in `view!`.

#### Scope & Deliverables
1. **Domain (`src/strategies/domain.rs`):**
   - `Strategy` Aggregate Root owning `StrategyId`, `StrategyName`, non-empty `BTreeSet<DomainCategory>` (multi-category!), optional `DomainNotes`, `Currency`, `financial_goal: Money`, `target_reserve: Money`, `max_per_event: Money`, `RiskPosture` (`Conservative`, `Moderate`, `Aggressive`), `target_date: CivilDate`, and `StrategyStatus`.
   - Pure goal-gap calculation combining `Strategy` targets with live `StrategyBalances` read from `LedgerService` (`total_equity = available_cash + protected_reserve + open_positions_cost_basis`, `remaining_to_goal = (financial_goal - total_equity).max_zero()`).
2. **Service Orchestration (`src/strategies/service.rs`):**
   - Creating a Strategy persists the `Strategy` row **and** invokes `LedgerService::provision_book` with an initial balanced opening entry splitting `starting_budget` into `Protected Reserve` (`target_reserve`) and `Available Cash` (`starting_budget - target_reserve`) against `Equity:Deposits`.
   - Updating `target_reserve` posts an explicit balanced transfer between `Available Cash` and `Protected Reserve` (rejecting increases that exceed free `Available Cash` with a clear plain-English message).
3. **Topcoat UI (`src/strategies/adapters/http.rs` & `src/shared/ui/mod.rs`):**
   - Wire `/strategies` in the left sidenav (`src/shared/ui/mod.rs`) using `href!`.
   - `/strategies` (index grid with multi-category badges, live equity vs. goal progress bar, reserve badge, deadline countdown), `/strategies/new` (guided multi-category creation form), and `/strategies/{strategy_id}` (the central Strategy Command Center hosting tabs/panels for **Goal Plan**, **Scoped Events**, **Active Trades**, and **Ledger**).

#### Exit Criteria
- Creating a Strategy via `POST /strategies` in both in-memory HTTP tests (`Router::handle`) and `#[sqlx::test]` creates its balanced ledger accounts (`Available Cash` + `Protected Reserve` = `Starting Budget`) and renders the Strategy Command Center with zero technical or accounting jargon.

---

### Slice 4 — Scoped Market Event Ingestion, Venue Sync & Archetype Matching (`src/market_events/`)

#### Goal & User-Visible Value
Enable users—from inside a Strategy—to sync, browse, and inspect real-world market events scoped to their Strategy's chosen categories and deadline window, automatically classifying each event into the 6 domains / 14 forecasting archetypes and computing pre-Playbook market-friction diagnostics (`pm-odds`).

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-collections-iterators-and-slices/SKILL.md` & `.agents/skills/rust-strings-formatting-io-and-fs/SKILL.md` — port and harden `refs/web/src/analysis/{catalog.rs, matcher.rs}` with zero-panic slice/iterator pipelines and bounded JSON payload parsing.
- `.agents/skills/rust-numerical-and-scientific-computing/SKILL.md` — compute exact `pm-odds` pre-plan microstructure metrics (`OutcomeBookSoA`, implied probability extraction, overround percentage, effective bid-ask spread friction, and `check_coherence` pricing anomalies) without `NaN` propagation on missing/one-sided quotes.
- `.agents/skills/postgresql-data-types-and-json/SKILL.md`, `.agents/skills/postgresql-indexing-and-search/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — `migrations/0004_market_events.sql` using `jsonb` for child market snapshots, PG 19 `INSERT ... ON CONFLICT (venue, event_ticker) DO UPDATE ... RETURNING` upserts, B-tree indexes on `(matched_domain, status, earliest_close_at)`, and GIN/`tsvector` search over titles & series tickers.
- `.agents/skills/exploiting-server-side-request-forgery/SKILL.md` & `.agents/skills/performing-ssrf-vulnerability-exploitation/SKILL.md` — harden the outbound venue HTTP client adapters (`Kalshi`, `Polymarket`) with pinned HTTPS scheme/host allowlists, strict connect/read timeouts, bounded response body sizes, and redirect refusal.

#### Scope & Deliverables
1. **Pure Domain & Matcher (`src/market_events/domain.rs`):**
   - `MarketEvent`, `ChildMarket`, `Venue` (`Kalshi`, `Polymarket`), `ArchetypeSlug` (exhaustive 14-variant enum replacing raw strings from `refs/web`), `MatchConfidence` (`0..=100`), and `EventMicrostructureSummary` (priced market count, overround, median effective spread drag, payoff headroom score, coherence flag, and settlement timestamp window).
   - **Strict UI copy rule on `EventMicrostructureSummary`:** Store typed fields in `domain.rs` and format plain-English badges at the UI edge (never persist equation IDs like `"E83–E84"` in user-facing labels).
2. **Adapters (`src/market_events/adapters/`):**
   - `venues.rs` — outbound `VenueCatalogGateway` implementations for Kalshi & Polymarket + deterministic `FakeVenueGateway` for offline tests; deduplicates repeated venue records by normalized `(venue, event_ticker)` within each sync batch and archives raw synced JSON batches to `rustfs` (`ArtifactObjectStore`) under `venue-sync/{venue}/{date}/{batch_id}.json`.
   - `db.rs` — `PgMarketEventRepo` & `InMemoryMarketEventRepo` supporting multi-category + deadline-window queries (`categories = ANY($1)` and `close_time <= $2`).
   - `http.rs` — Strategy-scoped series browser & one-click sync shard (`/strategies/{strategy_id}/events`, `#[shard]` category/deadline/search filter, and `/strategies/{strategy_id}/events/{event_id}` overview with manual forecast-style override).

#### Exit Criteria
- All 14 archetype classification unit tests pass; venue gateway SSRF/timeout/malformed-JSON tests pass; Strategy-scoped event sync filters strictly to the Strategy's selected `DomainCategory` set and deadline.

---

### Slice 5 — Macro Strategy Goal Planner (`src/planning/` Powered by `crates/universal-planner`)

#### Goal & User-Visible Value
Deliver the core optimization feature: from a Strategy, the user clicks **"Build Goal Plan"**. Using the Strategy's live `Available Cash` (from `LedgerService`), `Protected Reserve`, `Financial Goal`, `Max Per Event`, `Risk Posture`, and `Target Date`, `src/planning/` invokes `crates/universal-planner` to **select the best events to pursue and divide the deployable budget into per-event budget envelopes**—without picking directional `Yes`/`No` options—and transitions the chosen posture into an active checklist once the user approves it.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-universal-plan-architecture-mpc-and-adaptation/SKILL.md` — use `universal_planner::plan::Plan` as the authoritative planning aggregate, enforce the compile-time 5-stage lifecycle firewall (`SolverRecommendation` → `Plan::approve_recommendation` → `ApprovedDecision`), enforce `K >= 2` comparative gates when ranking postures, and record append-only `PlanRevisionSnapshot` lineage.
- `.agents/skills/rust-constrained-conic-milp-and-stochastic-optimization/SKILL.md` — formulate joint event selection ($y_i \in \{0, 1\}$ `CvarVarKind::Binary`) and continuous/integer dollar envelope allocation ($B_i$ `CvarVarKind::Integer` in whole dollars or cents) as a Rockafellar–Uryasev `CvarProblem` solved via `solve_cvar_milp` / `solve_cvar_conic`, with independent post-solve hard-feasibility audits.
- `.agents/skills/rust-probabilistic-forecasting-qmc-and-value-of-information/SKILL.md` — generate correlated multi-event return/drawdown scenarios (sharing category/series shock factors via 53-bit Owen-scrambled `predict::sobol` + `CrnStreamPool`) and compute `predict::voi::evaluate_evpi_gate` priority scores so picks are ordered by *"where your Playbook research matters most first."*
- `.agents/skills/rust-resource-efficiency-frontiers-and-dual-optimization/SKILL.md` & `.agents/skills/rust-scheduling-dags-pert-and-rcpsp/SKILL.md` — model diminishing marginal returns per single event (preventing 100% concentration into one event) and time-window eligibility (`close_time <= target_date`, favoring earlier capital turnover when two events have comparable quality).
- `.agents/skills/rust-arena-soa-numerics-and-zero-alloc-verification/SKILL.md` & `.agents/skills/rust-concurrency-atomics-and-async-core/SKILL.md` — pre-allocate `PermArena`/`EpochArena`/`ScratchArena` cleanly and offload CPU-bound `universal-planner` solves onto `tokio::task::spawn_blocking` so async HTTP worker threads never stall.
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` — `migrations/0005_strategy_plans.sql` persisting `strategy_plans`, append-only `strategy_plan_revisions`, and `strategy_plan_picks` (enforcing at most one `active` plan per `strategy_id` via `UNIQUE (strategy_id) WHERE status = 'active'` and forbidding duplicate event recommendations via `UNIQUE (plan_id, market_event_id)` and `UNIQUE (plan_id, normalized_event_ticker)`).

#### Mathematical Bridge & Guardrails (`src/planning/service.rs` + Solver Adapter)
1. **Pre-Processing Deduplication & Event Opportunity Scoring (Direction-Neutral):**
   - **Deduplicate before any processing:** Before scoring, scenario generation, or solver formulation begins, filter and deduplicate candidate `MarketEvent`s by `market_event_id` and normalized `event_ticker` (trimmed, case-folded) — keeping a single canonical candidate (preferring the lowest-friction / highest-confidence listing if duplicates exist) so the Plan can **never** recommend the same event more than once.
   - Filters deduplicated candidate `MarketEvent`s to `event.domain ∈ strategy.categories`, open status, and settlement on or before `strategy.target_date`.
   - Computes each event's **direction-neutral opportunity profile** from Slice 4's `EventMicrostructureSummary`: fee/spread efficiency, mid-range payoff leverage (penalizing `98¢` near-certainty lockups that risk \$98 to make \$2), multi-bracket pricing slack, archetype match confidence, and days-to-resolution turnover bonus.
   - If an event *already* has a saved Slice 6 Playbook forecast on a subsequent replan, incorporates its confirmed shrunk edge while still allowing the Playbook to own option selection.
2. **Joint Selection & Budget-Envelope `CvarProblem`:**
   - **Decision variables:** Selected event indicators and exact minor-unit / whole-dollar budget envelopes $B_i$ for each candidate event $i$.
   - **Hard constraints (`CvarLinearConstraint`):**
     - Shared deployable budget: $\sum_i B_i \le \text{available\_cash}$ (`Protected Reserve` is never included in deployable cash).
     - Per-event bounds & minimum meaningful envelope: $B_{\min} y_i \le B_i \le \text{max\_per\_event} \cdot y_i$ (no \$0.15 dust allocations), and total active pick cap $\sum_i y_i \le K_{\max}$ so the user gets a focused, researchable checklist.
     - Diversification caps per `DomainCategory` and per `series_ticker` so correlated events cannot dominate the plan.
     - Downside guardrail (`cvar_cap` & `risk_aversion` calibrated by `RiskPosture`).
   - **Goal-feasibility honesty check:** Compares achievable expected return range under the user's reserve, deadline, and risk guardrails against `remaining_to_goal`. If `remaining_to_goal` exceeds the safe upper envelope, flags a plain-English advisory (*"Under your current reserve and deadline, a realistic target gain is \$45–\$85. You can pursue this plan as Step 1 or widen your deadline/budget"*) instead of chasing reckless variance.
3. **Comparative Postures & Approval Workflow:**
   - Evaluates three candidate postures via `universal_planner::compare::compare_alternatives` (*Cautious Reserve-First*, *Balanced Goal Path*, *Active Pace*) when $K \ge 2$ feasible postures exist (falling back to `evaluate_standalone` when $K = 1$).
   - User reviews the picked events + assigned budget envelopes (zero `Yes`/`No` option bias) and clicks **"Agree & Start Plan"**, invoking `Plan::approve_recommendation(..., WORKSPACE_APPROVER_ID)` and persisting `ApprovedDecision` picks ordered by research priority.

#### Exit Criteria
- Unit & property tests prove duplicate candidate events (same `market_event_id` or normalized `event_ticker`) are deduplicated before processing and never recommended twice, $\sum B_k \le \text{available\_cash}$, $B_k \le \text{max\_per\_event}$, post-deadline events never enter a plan, correlated series caps hold, and unapproved `SolverRecommendation`s cannot be executed; Topcoat Plan UI renders plain-English event picks, budget envelopes, and realistic goal-pace feedback.

---

### Slice 6 — Guided Event Playbooks, Option Sizing & Closed-Loop Plan Rebalancing (`src/playbooks/`)

#### Goal & User-Visible Value
Once a Plan is agreed upon, the user clicks each picked event in their Plan checklist to open its **Guided Playbook**. `crates/pm-core`, `crates/pm-models`, and `crates/pm-odds` translate the user's plain-English domain inputs into calibrated probabilities, strip market fees/overround, identify which specific option(s) (`Buy Yes`, `Buy No`, bracket split, or `Skip`) hold a real edge, and size exact whole-contract stakes **strictly inside that pick's Plan-assigned budget envelope**—letting the user either **Confirm Purchase to Ledger** or **Skip Pick & Rebalance Plan**.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-numerical-and-scientific-computing/SKILL.md` & `.agents/skills/rust-arena-soa-numerics-and-zero-alloc-verification/SKILL.md` — wire all 14 `pm-models` calculators (`WeibullDeadline`, `CompetingRisks`, `Gbm`, `barrier`, `plurality`, `NegBin`/`Poisson`, `ordered_probit`, `Normal`/`StudentT`, `ratings::elo_prob`, `davidson::three_way`, `bradley_terry::field_win`, `Emos`, `softmax_with_lse`) into `pm-odds` (`OutcomeBookSoA`, `ProbabilityModelSoA`, `extract_implied_probabilities`, `effective_bid_ask`, `baker_mchale_shrinkage`, `optimize_multi_outcome_kelly`).
- `.agents/skills/rust-universal-plan-architecture-mpc-and-adaptation/SKILL.md` — connect Playbook outcomes back to `src/planning/`: confirming a trade transitions the pick to `ExecutedAction` and opens a `PositionLot` in `src/ledger/`; skipping a no-edge pick releases its unused envelope and triggers an optional `RevisionTrigger` replan across remaining/standby events.
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` & `.agents/skills/postgresql-data-types-and-json/SKILL.md` — `migrations/0006_playbook_forecasts.sql` storing saved Playbook step inputs (`jsonb`), structured option comparisons (`jsonb`), envelope-bounded stake/contract recommendations (`BIGINT` minor units + `INTEGER` contract count), and link to `plan_pick_id`.
- `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — verify a user cannot confirm a trade whose total cost + estimated fee exceeds either the pick's remaining Plan envelope $B_k$ or the Strategy's live `Available Cash` in `src/ledger/`.

#### Scope & Deliverables
1. **Playbook Specification & Forecast Engine (`src/playbooks/domain.rs`):**
   - Ports `refs/web/src/playbooks/{spec.rs, engine.rs}` cleanly onto strongly typed `ArchetypeSlug` and `Money` envelopes (preserving 6th-grade plain-English prompts and zero math/crate jargon).
2. **Envelope-Bounded Option & Whole-Contract Sizer (`src/playbooks/service.rs`):**
   - Replaces the isolated `deployable` assumption of `refs/web/src/playbooks/strategy.rs` with **Plan-Envelope Sizing**:
     - Effective cap for pick $k$: $E_k = \min(\text{pick\_remaining\_envelope}, \text{strategy\_available\_cash}, \text{strategy\_max\_per\_event})$.
     - Uses `pm_odds::baker_mchale_shrinkage` (single binary/primary option) or `pm_odds::optimize_multi_outcome_kelly` (multi-bracket mutually exclusive books) scaled by the Strategy's `RiskPosture`, converts to **whole integer contracts** at the effective ask price + venue fee model, and verifies exact `Money` cost + fee $\le E_k$.
     - When no option clears fees + uncertainty shrinkage, recommends **`Skip — No Clear Advantage`** and offers one-click **`Release Budget & Rebalance Plan`**.
3. **One-Click Trade Confirmation to Ledger:**
   - User reviews (or adjusts downward within $E_k$) the contract count, actual fill price, and fee, then clicks **"Confirm Trade"** → calls `LedgerService::record_trade_open` (`Available Cash` → `Open Positions` + `Trading & Venue Fees` + new `PositionLot`) and marks the Plan pick `Entered`.
4. **Topcoat Interactive Playbook Workspace (`src/playbooks/adapters/http.rs`):**
   - `/strategies/{strategy_id}/picks/{pick_id}/playbook` with reactive Topcoat `#[shard]` / `#[procedure]` live recalculation, Plan Envelope usage meter, option comparison table (*Market Price*, *Fair Chance*, *Your Forecast*, *Difference*, *Suggested Action*, *Contracts & Cost*), Confirm Trade drawer, and Skip & Rebalance action.

#### Exit Criteria
- Unit tests across all 14 archetypes verify simplex validity, fee clearing, whole-contract rounding, and strict $E_k$ envelope adherence; vertical-slice HTTP + PG 19 tests verify confirming a Playbook trade opens an exact `PositionLot` in `src/ledger/` and skipping a pick cleanly rebalances the active Plan.

---

### Slice 7 — Grounded Playbook Research, Live Data Autofill & File/Note Imports (`src/research/`)

#### Goal & User-Visible Value
Give users fast, grounded research tools right inside each Playbook step—powered by local web search (`g-searxng` in `docker-compose.yml`), live structured public feeds, and pasted or uploaded research notes/CSVs archived in `g-rustfs`—so users can answer Playbook questions with real evidence without leaving their Strategy flow.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-concurrency-atomics-and-async-core/SKILL.md` — enforce strict per-request timeouts, cancellation-safe HTTP calls, and bounded concurrency when querying local search, optional local summarization, or live structured data feeds.
- `.agents/skills/rust-strings-formatting-io-and-fs/SKILL.md` & `.agents/skills/performing-directory-traversal-testing/SKILL.md` — sanitize Topcoat `Multipart` uploads (`next_field().await?`), enforce strict `BodyLimit` caps, strip client path components, and store raw research attachments under UUID-keyed objects in `rustfs`.
- `.agents/skills/exploiting-server-side-request-forgery/SKILL.md`, `.agents/skills/performing-ssrf-vulnerability-exploitation/SKILL.md` & `.agents/skills/testing-for-xss-vulnerabilities/SKILL.md` — restrict search/feed outbound requests to configured endpoints, validate returned citation URLs strictly to `http://` or `https://` schemes (blocking `javascript:`, `data:`, `file:`), and escape all third-party snippets in Topcoat `view!`.
- `.agents/skills/postgresql-data-types-and-json/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — `migrations/0007_research_briefs.sql` caching grounded briefs and validated `jsonb` source lists keyed by `(market_event_id, scope_key)` via atomic `INSERT ... ON CONFLICT DO UPDATE`.

#### Scope & Deliverables
1. **Grounded Research Service (`src/research/`):**
   - Ports `refs/web/src/services/{research.rs, live_feeds.rs}` and `parse_agent_reply` behind clean outbound ports (`SearchGateway`, `SummarizerGateway`, `LiveFeedGateway`, `ArtifactObjectStore`).
   - Connects to `SEARXNG_BASE_URL` (`http://127.0.0.1:8888/`) for top deduplicated web snippets; degrades gracefully to clickable source links or a friendly plain-English notice when offline (never mentioning `SearXNG` or `Ollama` in UI text).
2. **Playbook Step Assistants (Topcoat Shards & Multipart Route):**
   - Per-step **"Look Up Current Data"** shard, **"Auto-Fill Latest Numbers"** button for supported macro/weather/asset/sports feeds, and **"Import Notes or File"** (`Multipart` upload archived to `rustfs` + `key: value` step parser).

#### Exit Criteria
- Offline/timeout tests confirm graceful plain-English fallback; XSS payload tests (`javascript:alert(1)` URLs and HTML-laden snippets) confirm safe filtering/escaping; `rustfs` attachment archival round-trips cleanly.

---

### Slice 8 — Early Sales, Event-Deadline Settlements, Track Record & Closed-Loop Goal Updates (`src/settlements/`)

#### Goal & User-Visible Value
Complete the full lifecycle of every open trade and forecast: users can record **confirmed early sales** (partial or full) at any time, and as **event deadlines** pass, Enver detects venue resolutions, posts/confirms balanced settlement entries in the Trading Ledger, scores Playbook forecast accuracy against entry market prices, and feeds realized gains/losses back into the Strategy and Plan (`ObservedTelemetry` → `goal_reached` or updated next-step Goal Plan).

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-universal-plan-architecture-mpc-and-adaptation/SKILL.md` — wrap realized trade P&L and settled outcomes in `ObservedTelemetry`, update Strategy state, evaluate innovation/goal-gap triggers, and commit a new `PlanRevisionSnapshot` when capital unlocks early or a deadline resolves.
- `.agents/skills/rust-numerical-and-scientific-computing/SKILL.md` — compute calibrated forecast accuracy scores using `pm_models::scoring` (`brier_binary`, `brier_multi`, `log_loss`, `crps`) mapped onto the intuitive `0..=100` plain-English Track Record scale (`refs/web/src/playbooks/track_record.rs`).
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` & `.agents/skills/postgresql-queries-and-dml/SKILL.md` — make deadline settlement posting strictly **idempotent** (`UNIQUE (lot_id, settlement_event_key)` + `FOR NO KEY UPDATE` on the `PositionLot`) so clicking "Check Deadlines & Settle" twice or running concurrent refreshes can never double-credit winnings.
- `.agents/skills/exploiting-race-condition-vulnerabilities/SKILL.md` & `.agents/skills/testing-for-business-logic-vulnerabilities/SKILL.md` — test partial-sale + deadline-settlement interleavings (e.g., bought 50 contracts, sold 20 early at `72¢`, remaining 30 settled at `100¢` or `0¢`) to prove exact cent conservation and zero double-settlement races.

#### Scope & Deliverables
1. **Confirmed Early Sale Workflow:**
   - On any open `PositionLot`, user enters contracts sold (`1..=contracts_remaining`), sale price, and exit fee.
   - Posts an atomic balanced transaction in `src/ledger/`: retires exact proportional cost basis from `Open Positions` (`lot_cost * sold / remaining` via deterministic integer division freeing exact remainder on final close), credits net proceeds to `Available Cash` (or chosen user cash sub-account), debits `Trading & Venue Fees`, and posts exact net difference to `Trading Gains` or `Trading Losses`.
2. **Event-Deadline Detection & Settlement Posting:**
   - Scans open lots & saved forecasts whose `MarketEvent` deadline has arrived or resolved on the venue (`extract_settled_outcomes`).
   - Stages a `Pending` settlement (or auto-confirms when user clicks **"Confirm Settlement"** on the Strategy / Ledger banner), retiring remaining `Open Positions` cost basis into `Available Cash` + `Trading Gains` (on win) or `Trading Losses` (on loss).
   - Scores the linked Playbook forecast (`Spot on`, `Beat the market`, `Close call`, `Missed`) and updates Strategy status automatically to `Goal Reached` when verified Ledger equity meets or exceeds `financial_goal`!
3. **Closed-Loop Plan Refresh:**
   - Unlocked cash from an early sale or settled deadline becomes immediately visible to `src/planning/` so the user can trigger a new Plan revision for the remaining gap to `financial_goal` before `target_date`.

#### Exit Criteria
- Multi-step lot accounting tests (open → partial sale → partial sale → deadline win/loss) balance to exact `0` minor units in every permutation; concurrent settlement refresh test proves strict idempotency; Strategy transitions to `Goal Reached` automatically when settled equity crosses `financial_goal`.

---

### Slice 9 — Unified Workspace Dashboard, Strategy Analytics & Production Hardening (`src/workspace_home/` Upgrade)

#### Goal & User-Visible Value
Upgrade `src/workspace_home/` and the root navigation shell (`src/shared/ui/mod.rs`) into a cohesive, real-time executive dashboard tying together active Strategies, upcoming Plan picks & deadlines, pending Ledger settlements, Account rollups, and Forecast Skill vs. Dollar P&L analytics—followed by a full workspace performance, accessibility, copy-hygiene, and defensive security audit.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/postgresql-query-planning-and-performance/SKILL.md` & `.agents/skills/postgresql-monitoring-and-troubleshooting/SKILL.md` — audit dashboard rollup queries with `EXPLAIN (ANALYZE, BUFFERS)` on PG 19, verifying index-only/index scans and zero N+1 query loops across Strategies, Plans, Forecasts, and Ledger splits.
- `.agents/skills/rust-performance-allocators-and-simd/SKILL.md` — verify zero heap allocations on `universal-planner` hot `ScratchArena` loops and sub-millisecond dashboard view rendering (`compile-time` escaped literals and direct numeric interpolation in Topcoat `view!`).
- `.agents/skills/performing-security-headers-audit/SKILL.md`, `.agents/skills/performing-clickjacking-attack-test/SKILL.md`, `.agents/skills/testing-cors-misconfiguration/SKILL.md` & `.agents/skills/testing-for-sensitive-data-exposure/SKILL.md` — attach hardened HTTP response headers (`Content-Security-Policy`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy`), verify error responses redact internal DB/IO details, and run an automated plain-language UI copy sweep across every route.

#### Scope & Deliverables
1. **Workspace Home & Navigation Polish (`src/workspace_home/` & `src/shared/ui/mod.rs`):**
   - Replace remaining placeholder `#...` anchors in `root_layout` with live `topcoat::runtime::link` (`href!(...)`) targets (`Dashboard`, `Strategies`, `Active Plans`, `Scoped Events`, `Track Record`, `Ledger`).
   - Dashboard cards:
     - **Active Strategies & Goal Pace:** Total equity, protected reserve intact, remaining dollar gap to goal, and days until deadline.
     - **Next Action Queue:** Unresearched Plan picks (ordered by Slice 5 priority), open trades with live market price drift toward/against forecast, and deadline settlements awaiting confirmation.
     - **Skill vs. Results Breakdown:** Forecast accuracy (`0..=100` vs. market) paired alongside Ledger realized gains, losses, and total fee drag by category and custom sub-account.
2. **Automated Copy-Hygiene & Architecture Suite (`tests/architecture_and_copy.rs`):**
   - Automated tests scanning rendered HTML across all pages/shards to assert zero forbidden technical/solver/accounting tokens appear in user-facing markup, and verifying module dependency rules (`domain.rs` / `service.rs` contain zero `topcoat` or `sqlx` imports).

#### Exit Criteria
- Full end-to-end vertical-slice test walks the entire user journey (`Create Multi-Category Strategy` → `Verify Seeded Ledger & Protected Reserve` → `Sync Scoped Events` → `Generate & Approve Goal Plan` → `Run Playbook Inside Pick Envelope` → `Confirm Trade Opening Lot` → `Record Partial Early Sale` → `Settle Remaining Lot at Deadline` → `Verify Goal Progress & Ledger Trial Balance == 0`), and all five global verification commands (§3.C) pass cleanly.

---

## 5. Cross-Slice Dependency & Hexagonal Port Collaboration Matrix

Each slice builds strictly on completed prior slices without circular module dependencies:

| Slice | Feature Module / Crate | Depends On (Public Handles / Crates Only) | Owns PostgreSQL 19 Tables / Storage |
| :--- | :--- | :--- | :--- |
| **1** | `crates/pm-*`, `src/shared/` | `crates/universal-planner`, `Money` | `0001_shared_extensions_and_types.sql`, `rustfs` bucket adapter |
| **2** | `src/ledger/` | `src/shared/` (`StrategyId`, `Money`, `ArtifactObjectStore`) | `0002_trading_ledger.sql` (`ledger_books`, `ledger_accounts`, `ledger_transactions`, `ledger_splits`, `ledger_lots` + deferred zero-sum trigger) |
| **3** | `src/strategies/` | `src/shared/`, `LedgerHandle` | `0003_strategies.sql` (`strategies`, `strategy_categories`) |
| **4** | `src/market_events/` | `src/shared/`, `crates/pm-core`, `crates/pm-models`, `crates/pm-odds`, `StrategyHandle` (read scope) | `0004_market_events.sql` (`market_events`), `rustfs` `venue-sync/` objects |
| **5** | `src/planning/` | `src/shared/`, `crates/universal-planner`, `crates/pm-odds`, `StrategyHandle`, `LedgerHandle`, `MarketEventsHandle` | `0005_strategy_plans.sql` (`strategy_plans`, `strategy_plan_revisions`, `strategy_plan_picks`) |
| **6** | `src/playbooks/` | `src/shared/`, `crates/pm-core`, `crates/pm-models`, `crates/pm-odds`, `StrategyHandle`, `PlanningHandle`, `LedgerHandle`, `MarketEventsHandle` | `0006_playbook_forecasts.sql` (`playbook_forecasts`) |
| **7** | `src/research/` | `src/shared/`, `MarketEventsHandle`, `PlaybooksHandle`, `searxng`, `rustfs` | `0007_research_briefs.sql` (`research_briefs`), `rustfs` `research-imports/` objects |
| **8** | `src/settlements/` | `src/shared/`, `crates/pm-models` (`scoring`), `StrategyHandle`, `PlanningHandle`, `PlaybooksHandle`, `LedgerHandle`, `MarketEventsHandle` | `0008_settlement_events.sql` (`settlement_events` idempotency log) |
| **9** | `src/workspace_home/`, `src/shared/ui/` | Read-only summary ports across `StrategyHandle`, `PlanningHandle`, `PlaybooksHandle`, `LedgerHandle`, `SettlementsHandle` | Security header layer, query plan indexes, architecture & copy test suite |
| **10** | `src/market_events/`, `src/planning/`, `src/playbooks/` | `src/shared/`, `crates/pm-odds`, `crates/universal-planner`, `StrategyHandle`, `MarketEventsHandle` | `0009_market_liquidity_and_filter_telemetry.sql` (basis-point quotes, top-of-book depth, volume/open-interest & expiration columns/indexes) |

---

## 6. Post-Baseline Refinement Slices (From [docs/STORM.md](STORM.md) Review)

### Slice 10 — Targeted Venue Sync, Liquidity & Zero-Slippage Markets Filter, and Funnel Diagnostics (`src/market_events/`, `src/planning/`, `src/playbooks/`)

#### Why This Slice Exists (`docs/STORM.md` Diagnosis)

Real-world testing with tight, small-bankroll multi-category Strategies (for example: `Available Cash = $20.00`, `Protected Reserve = $5.00`, `Per-Event Limit = $4.00`, `Remaining Goal Gap = $50.00`, 7-day settlement window, `Weather & Climate` + `Counts & Milestones`, `Aggressive` posture) exposed `Eligible Events - 0` (`"No eligible open events match your strategy's categories and target date yet. Sync events first."`) alongside deeper gaps in how raw venue payloads are filtered before planning:

1. **Unfiltered Single-Page Auto-Sync (`src/planning/service.rs` & `src/market_events/adapters/venues.rs`):**
   - `build_goal_plan` auto-synced a single unpaginated `limit: 50` page with no `cursor` loop.
   - **Kalshi** `/trade-api/v2/events` fetched the first 50 open events globally without `max_close_ts` or series scoping, drowning out niche/short-horizon categories.
   - **Polymarket** `/events` only passed `tag_slug` when `req.categories.len() == 1`; any multi-category Strategy (`categories.len() >= 2`) skipped category tags completely and pulled the top 50 global volume events (dominated by Politics, Sports, and Crypto).
2. **Resolution Window vs. Dispute-Buffer `close_time` Mismatch:**
   - `venues.rs` only inspected `close_time` while ignoring `expected_expiration_time` and `strike_date`. Because venues routinely set `close_time` / `latest_expiration_time` weeks out as a legal settlement buffer for events resolving *this week*, valid near-term events were falsely rejected as post-deadline.
3. **Lifecycle Status & Contract-Structure Traps in Raw Venue JSON:**
   - `MarketStatus::from_venue_status` defaulted unrecognized venue statuses (`"initialized"`, `"unopened"`, `"determined"`, `"disputed"`) to `MarketStatus::Open`, allowing untradable or already-decided contracts to masquerade as open.
   - Multi-leg parlay / multivariate (`mve_collection_ticker` / `mve_selected_legs`) markets and non-standard / non-`$1.00`-binary contracts (`market_type != "binary"` or `notional_value_dollars != "1.00"`) were not filtered out during ingestion.
   - Four-decimal dollar strings (`"0.5600"`) were rounded immediately to `u8` integer cents (`0..=100`), losing sub-cent spread fidelity on tenth-cent series (`price_ranges.step`).
4. **Missing Liquidity, Depth, Slippage & Fee-Override Signals:**
   - `KalshiMarketDto` and `GammaMarketDto` dropped `yes_bid_size_fp`, `yes_ask_size_fp`, `no_bid_dollars`, `no_ask_dollars`, `volume_fp`, `volume_24h_fp`, `open_interest_fp`, `can_close_early`, `fee_multiplier_override`, and `fee_waiver_expiration_time`.
   - **Entry & exit liquidity invariant:** Volume alone does not equal current order-book liquidity, and liquidity matters **at entry** even when holding to `$1.00` resolution (both for execution friction/slippage and for whether `market_pct` reflects real price discovery rather than a single stale retail quote).
   - **Two-tier slippage check:** Comparing top-of-book executable dollar depth (`ask_dollars × ask_size_fp`) directly against the Strategy's `max_per_event` (e.g., `10` contracts at `$0.56` = `$5.60 >= $4.00` per-event cap) proves **zero-slippage execution** directly from bulk `/events` JSON—reserving full `/markets/{ticker}/orderbook` fetches strictly for Playbooks whose target stake exceeds top-of-book size.
   - **Fee & holding-horizon asymmetry:** Kalshi taker fees follow the variance curve $\lceil \theta \cdot C \cdot P(1 - P) \rceil$ (modulated by `fee_multiplier_override` / `fee_waiver_expiration_time`) rather than a flat `%` of spend, while holding to `$1.00` / `$0.00` expiration incurs zero exit fee compared to paying a second taker fee on an early market sale.
   - **Max upside vs. Expected Net PnL:** `(1.00 - ask) * qty - fees` measures conditional max profit if the contract wins (which trivially favors `2¢` longshots), whereas Expected Net PnL requires a probability forecast $p$: $\mathbb{E}[\text{Net PnL}] = \text{qty} \cdot (p - \text{ask}) - \text{fees}$, with ROI measured on all-in capital invested (`principal + entry_fee`). Stage 1 (`market_events` + `planning`) therefore remains direction-neutral while screening out illiquid/unfillable traps; Stage 2 (`playbooks`) computes true edge, EV, ROI, and depth-aware fills once $p$ is estimated.
5. **Opaque Empty-State UX:**
   - When `0` events survived `prepare_plan_candidates`, the Goal Plan page showed `"Sync events first"` (even right after auto-syncing) with no explanation of *why* events were excluded and no direct link to edit Strategy categories, target date, or limits.

#### Skills to Apply on This Slice
- *Always-Active Baseline Skills (§3.A)*, plus:
- `.agents/skills/rust-collections-iterators-and-slices/SKILL.md` & `.agents/skills/rust-strings-formatting-io-and-fs/SKILL.md` — bounded multi-page cursor/tag sync pipelines, fixed-point 4-decimal dollar parsing into exact integer basis points (`0..=10_000`), and zero-panic DTO validation.
- `.agents/skills/rust-numerical-and-scientific-computing/SKILL.md` — exact fee-override propagation, top-of-book dollar-depth vs. envelope slippage bounds, and multi-level order-book VWAP fill calculation without `NaN` propagation.
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md`, `.agents/skills/postgresql-data-types-and-json/SKILL.md` & `.agents/skills/postgresql-indexing-and-search/SKILL.md` — `migrations/0009_market_liquidity_and_filter_telemetry.sql` adding indexed resolution-window, 24h-volume, open-interest, and top-of-book depth columns/JSONB fields for fast Strategy-scoped pre-filtering.
- `.agents/skills/exploiting-server-side-request-forgery/SKILL.md` — maintain strict pinned-host HTTPS allowlists, redirect refusal, per-request timeouts, and total byte budgets across paginated `/events` and on-demand `/orderbook` requests.

#### Scope & Deliverables

1. **Category-Targeted, Bounded-Pagination Venue Ingestion (`src/market_events/`):**
   - **Polymarket fan-out:** Query each selected `DomainCategory` tag in `req.categories` (not only when `categories.len() == 1`), deduplicating merged batches by normalized slug/ticker within a bounded request budget.
   - **Kalshi deadline & cursor pagination:** Pass close/expiration window parameters where supported and follow `cursor` up to a strict bounded page cap (e.g., 3–4 pages within timeout/byte guardrails) until matching in-category, pre-deadline candidates are found or pages are exhausted.
   - **Contract hygiene & status accuracy:**
     - Map `"initialized"` / `"unopened"` and `"determined"` / `"disputed"` explicitly so `MarketStatus::from_venue_status` **never** defaults unknown statuses to `MarketStatus::Open`.
     - Exclude multivariate/parlay (`mve_collection_ticker` present or non-empty `mve_selected_legs`) and non-standard / non-`$1.00`-notional contracts from standard binary/bracket Playbook matching.
     - Compute effective resolution timestamp preferring `expected_expiration_time` (falling back to `strike_date`, then `close_time`) so settlement-dispute buffers do not disqualify near-term events, while still tracking `close_time` as the trading cutoff (`close_time > now`).
   - **Richer `ChildMarket` & `EventMicrostructureSummary` fields:**
     - Parse quotes in exact basis points (`u16` in `0..=10_000`, preserving `"0.5600"` and sub-cent ticks) alongside explicit `no_bid_bps` / `no_ask_bps`.
     - Parse `yes_bid_size_fp`, `yes_ask_size_fp`, `volume_fp`, `volume_24h_fp`, `open_interest_fp`, `can_close_early`, `fee_multiplier_override`, and `fee_waiver_expiration_time` (adjusting effective $\theta$ when active fee waivers or multipliers apply).

2. **Pre-Plan Markets Filter & Liquidity-Aware Candidate Scoring (`src/planning/domain.rs`):**
   - Upgrade `prepare_plan_candidates` into a transparent, multi-stage **Markets Filter** recording exact `FilterFunnelCounts` (`total_evaluated`, `duplicates_removed`, `excluded_closed_or_unopened`, `excluded_non_binary_or_parlay`, `excluded_wrong_category`, `excluded_after_target_date`, `excluded_unpriced_or_illiquid`, `eligible_count`).
   - **Hard market-quality gates:** Reject dead/ghost books lacking usable two-sided or executable quotes, extreme spread traps where round-trip friction destroys short-horizon edge, or zero active liquidity.
   - **Direction-neutral scoring upgrades (`score_candidate_direction_neutral`):**
     - **Zero-slippage depth score:** Reward events whose top-of-book executable dollar depth (`ask_price × ask_size`) comfortably covers `min(max_per_event, available_cash)` with zero price impact; down-weight thin books where even a `$4.00`–`$25.00` envelope would walk the book.
     - **Price-discovery reliability:** Factor `volume_24h` and `open_interest` into confidence so thinly traded noise quotes cannot outrank active, well-discovered markets.
     - **Holding-to-resolution fee efficiency:** Favor events resolving cleanly inside the Strategy's window where holding to settlement avoids early-exit taker fees.

3. **Depth-Aware Playbook Sizing & Optional On-Demand Order Book Check (`src/playbooks/`):**
   - Compare each recommended leg's `contracts` against `yes_ask_size_fp` (or `no_ask_size_fp`, derived from `yes_bid_size_fp` on unified binary books).
   - When `contracts <= top_of_book_size`, badge the recommendation in plain English as fillable at the current displayed price; when `contracts > top_of_book_size`, either fetch bounded `/orderbook` levels through an outbound venue port to compute true volume-weighted average fill price + slippage or cap/warn the user before confirming the trade.
   - Report ROI consistently against total invested capital (`(net_profit / (principal + entry_fee)) * 100`).

4. **Actionable Filter-Funnel Empty State & Guardrail Shortcuts (`src/planning/adapters/http.rs`):**
   - Replace the static `"Sync events first"` error with an honest, plain-English **Filter Summary Card** showing exactly where synced events were filtered out (e.g., *"Synced 140 open events: 112 were in other categories, 21 settle after Dec 27, 2026, and 7 had thin or missing prices"*) alongside one-click actions to **Refresh Events** or **Edit Strategy Categories & Target Date** (`/strategies/{strategy_id}?tab=settings`).

#### Exit Criteria
- Unit tests verify `"initialized"` / `"determined"` / MVE parlay / non-binary markets never pass as `Open` binary candidates, `expected_expiration_time` inside `target_date` is accepted even when dispute-buffer `close_time` extends past `target_date`, multi-category Polymarket & paginated Kalshi syncs cover all selected Strategy categories, top-of-book depth vs. `max_per_event` accurately flags zero-slippage vs. thin-book candidates, and the Goal Plan UI renders plain-English filter-funnel diagnostics and direct guardrail edit links with zero technical jargon; all five global verification commands (§3.C) pass cleanly.
