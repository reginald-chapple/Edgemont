# Edgemont Power Mode — Formula Language & Custom Modeling Workbench (`DSL.md`)

> **Schedule Note:** This feature is planned as a **post-End-to-End-Test addition** after the core Edgemont vertical slices and E2E verification are complete. This document is the single source of truth for its architecture, language specification, curated function catalog, modular-monolith boundaries, mandatory `.agents/skills` governance, and phased implementation roadmap.

---

## 1. Vision & Architectural Fit

Edgemont already ships two high-performance, stateless ISO C++23 math engines (`libgravity_planner` and `libwheel_math`) bridged into `.NET 10` via zero-allocation `[LibraryImport]` P/Invoke (`Edgemont.Planning.Native`). **Power Mode** puts an expressive, Excel-familiar **Formula Language** on top of those engines—paired with a rich general-purpose math, statistics, distribution, and vector catalog—so advanced users can:

1. **Compose existing models** in one expression (`PYTHAGOREAN_EXP` → `LOG5` → `KELLY`, or `DIXON_COLES` → `IMPLIED_PROBS` → `VAR_CVAR`).
2. **Build custom models Edgemont does not ship out of the box** using standard math, probability distributions, regressions, exponential smoothing, and vector transforms—then feed the resulting probabilities or series straight into Edgemont's sizing, coherence, and risk kernels.
3. **Query live Edgemont workspace data safely** via allow-listed `Dataset.Column` references without writing raw SQL or violating DDD module boundaries.

### End-to-End 4-Layer Architecture

```text
┌────────────────────────────────────────────────────────────────────────────┐
│  UI Layer: ASP.NET Core MVC + htmx 4 + Bootstrap 5.3 (/Workbench)          │
│  Formula editor -> hx-post -> 200 <hx-partial> (result) | 422 (caret err)  │
└───────────────────────────────────┬────────────────────────────────────────┘
                                    │ Formula text + optional strategy scope
                                    ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  Layer 1: Formula Parser & Evaluator (C# — Edgemont.Modules.Workbench)     │
│  - Strip optional leading '='; tokenize -> Pratt / Recursive-Descent AST   │
│  - Zero third-party parser NuGet dependencies                              │
│  - Supports: let bindings, named args, .field access, array literals,      │
│    Dataset.Column[filters], automatic scalar-to-vector lifting             │
│  - Enforces: AST depth/node caps, evaluation step budget, CancellationToken│
└──────────────────┬───────────────────────────────────┬─────────────────────┘
                   │ Dataset.Column refs               │ Function dispatch
                   ▼                                   ▼
┌─────────────────────────────────────────┐ ┌────────────────────────────────┐
│  Layer 2: Data Resolver (C# Contracts)  │ │  Layer 3: Math & Interop       │
│  - Explicit compile-time allow-list     │ │  - Basic vector ops: .NET 10   │
│  - Dispatches to owning module's        │ │    System.Numerics.Tensors     │
│    IFormulaDatasetProvider (*.Contracts)│ │    TensorPrimitives (SIMD)     │
│  - NpgsqlDataReader -> contiguous       │ │  - Domain/Stats kernels:       │
│    double[] (READ ONLY tx, row cap,     │ │    existing [LibraryImport]    │
│    explicit BIGINT cents -> double $)   │ │    with fixed (double* p)      │
└─────────────────────────────────────────┘ └───────────────┬────────────────┘
                                                            │ Zero-copy C ABI
                                                            ▼
                                            ┌────────────────────────────────┐
                                            │  Layer 4: C++23 Math Engines   │
                                            │  - libwheel_math (Boost.Math)  │
                                            │  - libgravity_planner          │
                                            │  Stateless, noexcept, thread-  │
                                            │  safe, 64-byte aligned scratch │
                                            └────────────────────────────────┘
```

### Reference Blueprint Decision: GridCraft (`refs/rust`) vs. TinyExpr++ (`refs/tinyexpr-plusplus`)

| Criterion | GridCraft (`refs/rust`) — **Selected Blueprint** | TinyExpr++ (`refs/tinyexpr-plusplus`) | NCalc / Pidgin (NuGet) |
| :--- | :--- | :--- | :--- |
| **License** | Apache-2.0 / MIT | zlib | MIT |
| **Value Model** | Typed values + arrays + automatic scalar-to-array lifting (`lift.rs`) | Scalar `double` only | Scalar / boxed `object` |
| **Modeling Catalog** | Full `math`, `stat`, `special`, `ets`, `financial`, `dynamic` (`LET`, `LAMBDA`, `FILTER`, `SORT`) | Basic math + small Excel subset | Minimal built-ins |
| **Metadata & Safety** | `FnSpec` registry (drives UI docs/autocomplete) + `exhausted()` work budget | Stateful C++ `te_parser` | No work budget / no named args in NCalc |
| **Edgemont Fit** | **Ideal blueprint** ported cleanly to zero-dependency C# + existing C++23 engines | Useful only as secondary syntax sanity check | Adds NuGet dependency for ~200 lines of code |

> **Zero-Dependency Policy:** Production `.NET` code currently depends only on `Npgsql` (`Directory.Packages.props`). Layer 1 MUST be implemented as a clean, zero-dependency hand-rolled Lexer + Pratt Parser + Evaluator in C# inspired by `refs/rust/` (no Rust toolchain, no NCalc, no Pidgin, no Dapper).

### Local Blueprint Reference Map (`refs/rust/` — Apache-2.0 / MIT, gitignored)

Point directly to these local reference files during implementation to avoid re-deriving edge cases:

| Reference Path | What to Reuse / Reference |
| :--- | :--- |
| `refs/rust/function-parity.md` | Full 514-function Excel parity inventory, category counts, and documented edge-case notes (`MOD`, `PERCENTRANK`, `F`/`T`/`GAMMA`/`WEIBULL`/`BETA` distributions, `FORECAST.ETS`). |
| `refs/rust/core/src/value.rs` & `arith.rs` | Core `Value` / `Array` / error semantics, numeric coercion, and checked arithmetic edge cases. |
| `refs/rust/formula/src/{lexer.rs, parser.rs, ast.rs}` | Clean recursive-descent/Pratt lexer, operator precedence, AST shape, and pretty-printer. |
| `refs/rust/calc/src/eval.rs` | Special forms (`IF`, `IFS`, `LET`, `LAMBDA`, `MAP`, `REDUCE`, `SCAN`) and evaluation work-budget guard (`exhausted()`). |
| `refs/rust/functions/src/{lib.rs, lift.rs}` | `FnSpec` registry metadata design and automatic scalar-to-vector array lifting (`lift.rs`). |
| `refs/rust/functions/src/{math.rs, stat.rs, special.rs, ets.rs, financial.rs, dynamic.rs}` | Exact mathematical formulas, distribution/special-function references, Holt-Winters ETS, financial solvers, and dynamic array combinators. |

---

## 2. Mandatory `.agents/skills` Governance

Before writing, modifying, or reviewing any code for this feature, load and apply the corresponding skills from `.agents/skills/`:

### A. Core C#, Modular Monolith & ASP.NET Core (All Slices W1–W6)
- `.agents/skills/modern-csharp/SKILL.md` — idiomatic `.NET 10` / `C# 14` (`ReadOnlySpan<T>`, `TensorPrimitives`, discriminated value representations, collection expressions).
- `.agents/skills/architecture/SKILL.md` — strict DDD Modular Monolith boundaries (`Edgemont.Modules.Workbench` may only reference `Edgemont.SharedKernel`, `Edgemont.Planning.Native`, and sibling `*.Contracts`; zero cross-module SQL table reads).
- `.agents/skills/aspnet-core/SKILL.md` — MVC controllers, DI registration in `Edgemont.Host`, cancellation propagation, structured `422` validation responses.
- `.agents/skills/code-analysis/SKILL.md`, `.agents/skills/analyzer-config/SKILL.md`, `.agents/skills/format/SKILL.md` — maintain `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, security rules at `error`, and `CS1591` XML documentation on all public APIs.

### B. C++23 Native Engines & Interop (Slice W3 — if adding Boost.Math distribution exports to `native/wheel_math`)
- `.agents/skills/cpp-iso-cpp23/SKILL.md`
- `.agents/skills/cpp-cmake-modules-and-project-architecture/SKILL.md`
- `.agents/skills/cpp-core-guidelines-and-modernization/SKILL.md`
- `.agents/skills/cpp-error-handling-and-contracts/SKILL.md`
- `.agents/skills/cpp-raii-move-semantics-and-smart-pointers/SKILL.md`
- `.agents/skills/cpp-compilers-portability-and-msvc/SKILL.md`
- `.agents/skills/cpp-verification-and-static-analysis/SKILL.md`
- `.agents/skills/cpp-secure-coding-and-hardening/SKILL.md`
- `.agents/skills/cpp-probabilistic-forecasting-choice-and-qmc/SKILL.md`
- `.agents/skills/cpp-numerical-calculus-odes-and-quadrature/SKILL.md`
- `.agents/skills/cpp-dotnet-interop-and-cli/SKILL.md` — `[assembly: DisableRuntimeMarshalling]`, `fixed (double* p = span)` + `[LibraryImport]`, `AlignedScratchBuffer`.
- `.agents/skills/cpp-code-review/SKILL.md`

### C. PostgreSQL 19 & Data Resolver (Slice W4)
- `.agents/skills/postgresql-schema-and-ddl/SKILL.md` — `0010_workbench_saved_formulas.sql` (`uuidv7()`, `timestamptz`, explicit constraints).
- `.agents/skills/postgresql-queries-and-dml/SKILL.md` — parameterized `NpgsqlDataReader` streaming into contiguous `double[]`.
- `.agents/skills/postgresql-data-types-and-json/SKILL.md` — exact `BIGINT` minor-unit `Money` conversion only at the solver/evaluator boundary.
- `.agents/skills/postgresql-indexing-and-search/SKILL.md` — indexes supporting filtered dataset slices.
- `.agents/skills/postgresql-concurrency-and-mvcc/SKILL.md` — `READ ONLY` transactions and statement timeouts so heavy analytical reads never block ledger writes.
- `.agents/skills/postgresql-query-planning-and-performance/SKILL.md`
- `.agents/skills/postgresql-security-and-auth/SKILL.md`

### D. Hypermedia UI — Razor + htmx 4 + Bootstrap 5.3 (Slice W5)
- `.agents/skills/htmx-core-requests-and-swapping/SKILL.md` — `hx-post`, `innerMorph`/`outerMorph`, `hx-disable` during evaluation, `hx-sync`.
- `.agents/skills/htmx-multi-target-history-and-boosting/SKILL.md` — `<hx-partial>`, `hx-status:422` inline error rendering, `Vary: HX-Request`.
- `.agents/skills/htmx-scripting-components-and-extensions/SKILL.md` — minimal `htmx.onLoad` wiring for editor keyboard shortcuts (`Cmd/Ctrl+Enter` to evaluate) and function-doc click-to-insert.
- `.agents/skills/htmx-security-debugging-and-migration/SKILL.md` — strict CSP, `hx-ignore` on rendered user formulas/text, anti-forgery CSRF header, zero `eval`/inline script injection.

### E. Defensive Security, Testing & Mandatory Pre-Completion Code Review (All Slices, Especially W4–W6)
- `.agents/skills/xunit/SKILL.md`, `.agents/skills/run-tests/SKILL.md`, `.agents/skills/test-anti-patterns/SKILL.md` — xUnit v3 on Microsoft.Testing.Platform (`TestContext.Current.CancellationToken`), invariant/oracle testing, no brittle mocks.
- `.agents/skills/exploiting-sql-injection-vulnerabilities/SKILL.md` *(defensive verification only)* — verify allow-list identifier resolution rejects every SQLi payload in automated tests.
- `.agents/skills/testing-for-xss-vulnerabilities/SKILL.md` *(defensive verification only)* — verify formula text, error messages, and saved formula names are strictly HTML-encoded and `hx-ignore`d.
- `.agents/skills/code-review/SKILL.md` — mandatory severity-tiered review before closing each slice.

---

## 3. Language Specification

### 3.1 Surface Syntax & Examples

Formulas accept an optional leading `=` (stripped by the lexer), `//` line comments, `/* ... */` block comments, case-insensitive function names, and multi-line `let` bindings:

```text
// 1. Quick sports win probability with optional/named arguments
= PYTHAGOREAN_EXP(750, 680, gamma: PYTHAGENPAT(750, 680, games: 162))

// 2. Composing native wheel_math models via record .field access
= KELLY(
    p: DIXON_COLES(1.65, 1.10, rho: -0.08).home_win,
    bid: 0.49,
    ask: 0.52,
    shrink: 0.25
  )

// 3. Building a custom model from general math + distributions + live data
let pnl = Settlements.NetPnl[domain: "Sports", last: 200];
let mu = MEAN(pnl);
let sigma = STDEV.S(pnl);
let sharpe_proxy = mu / sigma;
let tail = VAR_CVAR(-pnl, alpha: 0.95);
RECORD(mean: mu, stdev: sigma, sharpe: sharpe_proxy, cvar95: tail.cvar)

// 4. Vectorized custom logistic model over a dataset slice
let z = (Dataset.FeatureA - MEAN(Dataset.FeatureA)) / STDEV.S(Dataset.FeatureA);
let p = SIGMOID(0.45 * z - 0.15);
MEAN(BRIER(p, Dataset.Outcome))
```

### 3.2 Grammar (EBNF)

```ebnf
Program        := '='? (LetStmt ';')* Expr ';'? EOF ;
LetStmt        := 'let' Ident '=' Expr ;

Expr           := OrExpr ;
OrExpr         := AndExpr ( 'OR' AndExpr )* ;
AndExpr        := CompareExpr ( 'AND' CompareExpr )* ;
CompareExpr    := AddExpr ( ('=' | '==' | '!=' | '<>' | '<' | '<=' | '>' | '>=') AddExpr )? ;
AddExpr        := MulExpr ( ('+' | '-') MulExpr )* ;
MulExpr        := PowerExpr ( ('*' | '/' | '%') PowerExpr )* ;
PowerExpr      := UnaryExpr ( '^' PowerExpr )? ;          (* right-associative *)
UnaryExpr      := ('-' | '+' | 'NOT') UnaryExpr | PostfixExpr ;
PostfixExpr    := Primary ( '%' | '.' Ident | '[' FilterList ']' )* ;

Primary        := NumberLiteral
                | StringLiteral
                | BoolLiteral                              (* TRUE | FALSE *)
                | ArrayLiteral                             (* '[' (Expr (',' Expr)*)? ']' *)
                | FunctionCall                             (* DottedIdent '(' ArgList? ')' *)
                | DatasetRef                               (* Ident '.' Ident *)
                | Ident
                | '(' Expr ')' ;

ArgList        := Arg ( ',' Arg )* ;
Arg            := ( Ident ':' )? Expr ;                    (* positional or named *)
FilterList     := Filter ( ',' Filter )* ;
Filter         := Ident ':' ( NumberLiteral | StringLiteral | BoolLiteral ) ;
DottedIdent    := Ident ( '.' Ident )* ;                   (* e.g. STDEV.S, NORM.DIST *)
```

> **Disambiguation Rules:**
> - `IDENT '('` is always a `FunctionCall` (supporting dotted Excel names like `NORM.DIST(...)` and `STDEV.S(...)`).
> - `IDENT '.' IDENT` not followed by `'('` is a `DatasetRef` when the left identifier is a registered dataset name (e.g., `Settlements.NetPnl`), or a `FieldAccess` when the left expression evaluates to a `Record` (e.g., `tail.cvar` or `DIXON_COLES(...).home_win`).
> - Positional arguments must precede named arguments; duplicate named arguments produce a compile-time diagnostic.

### 3.3 Value Type System (`FormulaValue`)

Implement `FormulaValue` as a compact, immutable C# discriminated representation (zero boxing for scalars where practical):

| Kind | Backing Type | Purpose |
| :--- | :--- | :--- |
| `Scalar` | `double` | Numbers, probabilities, ratios, dollars |
| `Bool` | `bool` | Logical predicates, masks, flags |
| `Text` | `string` | Filter labels, enum presets (e.g., `"Sports"`, `"MakerTaker"`) |
| `Vector` | `ReadOnlyMemory<double>` | Contiguous `double[]` columns/series (zero-copy pinned for C++ `[LibraryImport]`) |
| `Matrix` | `(ReadOnlyMemory<double> Data, int Rows, int Cols)` | Row-major matrices for MILP/EVPI/multi-outcome solvers |
| `Record` | `IReadOnlyDictionary<string, FormulaValue>` | Multi-field outputs from native structs (`.home_win`, `.draw`, `.cvar`, `.evpi`) |
| `Lambda` | `(IReadOnlyList<string> Params, ExprNode Body, ClosureEnv)` | First-class anonymous functions for `MAP`, `FILTER`, `REDUCE` (non-recursive, budget-checked) |

### 3.4 Automatic Scalar-to-Vector Lifting (from GridCraft `lift.rs`)

Every function registered in the `FnSpec` catalog declares which parameters expect scalars (`ScalarMask`). When invoked:
1. If all scalar-typed arguments are `Scalar`, invoke the function directly → `Scalar` (or `Record`).
2. If one or more scalar-typed arguments are `Vector` of length `N` (and all other vector arguments have length `N`, while scalar arguments broadcast across `N`), the dispatcher allocates a single result `double[N]` and evaluates elementwise—checking the work budget and `CancellationToken`.
3. Mismatched vector lengths (e.g., `Vector(50)` + `Vector(12)`) immediately return a structured `FormulaDiagnostic` (`ERR_SHAPE_MISMATCH`) with the exact source span.
4. Basic binary/unary arithmetic (`+`, `-`, `*`, `/`, `^`, unary `-`) dispatches directly to `.NET 10` `System.Numerics.Tensors.TensorPrimitives` on `ReadOnlySpan<double>` for hardware SIMD acceleration (ARM NEON / AVX2) without leaving managed memory.

### 3.5 Error Diagnostics, Numeric Hygiene & Resource Guardrails

| Guardrail | Policy |
| :--- | :--- |
| **Diagnostics** | All lex/parse/type/domain errors return `Result<FormulaEvaluationResult>` with `FormulaDiagnostic(Code, PlainEnglishMessage, StartOffset, Length, Line, Column)`. Never throw exceptions for user mistakes. |
| **Source & AST Caps** | Max formula length `8,192` chars; max AST depth `32`; max AST nodes `512`; max `let` bindings `32`. |
| **Work Budget (`exhausted()`)** | Per-evaluation operation counter (default `250,000` scalar ops) + `CancellationToken` timeout (default `3s`). Prevents `SEQUENCE(10000000)` or nested `MAP` DoS. |
| **Data Caps** | Max `100,000` rows per dataset column ref; `SET TRANSACTION READ ONLY`; PostgreSQL `statement_timeout = '2000ms'`. |
| **NaN / Infinity** | Domain violations (e.g., `LN(-1)`, `1/0`, invalid `rho` in `DIXON_COLES`) return structured domain errors rather than propagating silent `NaN`/`Infinity`. |
| **Money Precision** | Persisted `Money` (`BIGINT` minor units) is converted to major-unit `double` (`minorUnits / 100.0`) explicitly by the dataset descriptor, documented in the column metadata (`Unit = "USD"`). |
| **NULL Policy** | Dataset providers define explicit null handling per column (`SkipNulls` default for analytical series, or `ErrorOnNull` for paired series) and report `SkippedNullCount` in evaluation metadata. |

---

## 4. Curated Function Catalog (`FnSpec` Registry)

Every function is registered via a single metadata record (modeled on GridCraft's `FnSpec`):

```csharp
public sealed record FormulaParamSpec(
    string Name,
    FormulaValueKind ExpectedKind,
    bool IsOptional = false,
    FormulaValue? DefaultValue = null,
    bool LiftableScalar = true,
    string Description = "");

public sealed record FormulaFnSpec(
    string Name,
    FormulaCategory Category,
    IReadOnlyList<FormulaParamSpec> Parameters,
    bool IsVariadic,
    string Signature,
    string Summary,
    string Example,
    FormulaFnDelegate Handler);
```

This single registry powers **parsing/argument binding**, **auto-lifting**, and the **searchable in-app Function Reference sidebar**.

### Tier A — Core Math, Rounding, Combinatorics & Logic *(C# `Math` + `TensorPrimitives`)*
Ported/curated from `refs/rust/functions/src/math.rs`:
- **Arithmetic & Roots:** `ABS`, `SIGN`, `SQRT`, `SQRTPI`, `POWER`, `EXP`, `LN`, `LOG`, `LOG10`, `PI`, `E`, `MOD`, `QUOTIENT`, `CLAMP`, `LERP`
- **Rounding:** `ROUND`, `ROUNDUP`, `ROUNDDOWN`, `MROUND`, `CEILING`, `FLOOR`, `INT`, `TRUNC`
- **Trigonometry & Hyperbolic:** `SIN`, `COS`, `TAN`, `ASIN`, `ACOS`, `ATAN`, `ATAN2`, `SINH`, `COSH`, `TANH`, `ASINH`, `ACOSH`, `ATANH`
- **Combinatorics & Transforms:** `FACT`, `COMBIN`, `PERMUT`, `SIGMOID`, `LOGIT`
- **Logic & Construction:** `IF`, `AND`, `OR`, `NOT`, `COALESCE`, `RECORD`

### Tier B — Statistics, Regression, Time-Series & Dynamic Arrays *(C# `TensorPrimitives` + `refs/rust/functions/src/{stat,dynamic,ets}.rs`)*
- **Aggregations & Moments:** `SUM`, `SUMSQ`, `SUMPRODUCT`, `PRODUCT`, `COUNT`, `AVERAGE` (alias `MEAN`), `MEDIAN`, `GEOMEAN`, `HARMEAN`, `TRIMMEAN`, `MIN`, `MAX`, `STDEV.S` (alias `STDEV`), `STDEV.P`, `VAR.S` (alias `VAR`), `VAR.P`, `AVEDEV`, `DEVSQ`, `SKEW`, `KURT`
- **Order Statistics & Ranking:** `PERCENTILE` (`PERCENTILE.INC`, `PERCENTILE.EXC`), `QUARTILE`, `LARGE`, `SMALL`, `RANK`, `PERCENTRANK`, `STANDARDIZE` (alias `ZSCORE`)
- **Bivariate & Linear Regression:** `CORREL` (alias `PEARSON`), `COVARIANCE.S`, `COVARIANCE.P`, `SLOPE`, `INTERCEPT`, `RSQ`, `STEYX`, `FORECAST.LINEAR`, `FISHER`, `FISHERINV`
- **Exponential Smoothing (from `ets.rs`):** `FORECAST.ETS`, `FORECAST.ETS.CONFINT`
- **Series & Vector Transforms:** `CUMSUM`, `DIFF`, `LAG`, `ROLLING_MEAN`, `ROLLING_STD`, `EWMA`, `SEQUENCE`, `FILTER`, `SORT`, `SORTBY`, `TAKE`, `DROP`, `UNIQUE`, `MAP`, `REDUCE`, `LAMBDA`

### Tier C — Probability Distributions & Special Functions *(Boost.Math via `native/wheel_math` OR ported from `refs/rust/functions/src/{special,stat}.rs`)*
- **Continuous Distributions:** `NORM.DIST`, `NORM.INV`, `NORM.S.DIST`, `NORM.S.INV`, `PHI`, `T.DIST`, `T.DIST.2T`, `T.INV`, `T.INV.2T`, `CHISQ.DIST`, `CHISQ.INV`, `F.DIST`, `F.INV`, `BETA.DIST`, `BETA.INV`, `GAMMA.DIST`, `GAMMA.INV`, `EXPON.DIST`, `WEIBULL.DIST`, `LOGNORM.DIST`, `LOGNORM.INV`
- **Discrete Distributions:** `POISSON.DIST`, `BINOM.DIST`, `BINOM.INV`, `NEGBINOM.DIST`, `HYPGEOM.DIST`
- **Special Functions:** `GAMMA`, `GAMMALN`, `ERF`, `ERFC`

> **Implementation Recommendation for Tier C:** Because `native/wheel_math` already links **Boost.Math**, adding a small `wheel_math/include/wheel_math/distributions.h` C ABI (stateless, `noexcept`, `double` in/out) gives 1e-14 accuracy across all inverse CDFs (`BETA.INV`, `GAMMA.INV`, `T.INV`, `CHISQ.INV`, `F.INV`) with ~150 lines of C++23 instead of re-porting ~1,500 lines of special-function approximations in C#. If you prefer zero C++ changes in Slice W3, `refs/rust/functions/src/special.rs` provides a pure-math reference that can be ported directly to C#.

### Tier D — Financial / Time-Value Primitives *(curated from `refs/rust/functions/src/financial.rs`)*
- `NPV`, `XNPV`, `IRR`, `XIRR`, `PV`, `FV`, `PMT`, `RATE`, `NPER`, `EFFECT`, `NOMINAL`

### Tier E — Edgemont Native Domain & Optimization Kernels *(Direct dispatch to existing `IWheelMathEngine` & `IPlanningMathEngine`)*

| DSL Function | Native Engine Method | Return Type |
| :--- | :--- | :--- |
| `PYTHAGOREAN_EXP(pf, pa, [gamma: 2.0], [shift: 0.0])` | `IWheelMathEngine.ComputePythagoreanExpectation` | `Scalar` |
| `PYTHAGENPAT(pf, pa, games)` | `wheel_math_pythagenpat_exponent` *(expose in `IWheelMathEngine`)* | `Scalar` |
| `LOG5(p_a, p_b, [home_rate: 0.5])` | `IWheelMathEngine.ComputeLog5WinProbability` | `Scalar` |
| `ELO(r_a, r_b, [home_adv: 0.0], [scale: 400.0])` | `IWheelMathEngine.ComputeEloWinProbability` | `Scalar` |
| `GLICKO1(r_a, rd_a, r_b, rd_b)` | `IWheelMathEngine.ComputeGlicko1WinProbability` | `Scalar` |
| `PLACKETT_LUCE(log_abilities)` | `IWheelMathEngine.ComputePlackettLuceWinProbabilities` | `Vector` |
| `BTD(beta_home, beta_away, home_adv, tie_param)` | `IWheelMathEngine.ComputeBradleyTerryDavidson` | `Record` (`.home_win`, `.draw`, `.away_win`) |
| `DIXON_COLES(lambda_home, mu_away, [rho: 0.0])` | `IWheelMathEngine.ComputeDixonColesMatchProbabilities` | `Record` (`.home_win`, `.draw`, `.away_win`) |
| `SKELLAM(lambda_home, lambda_away)` | `IWheelMathEngine.ComputeSkellamMatchProbabilities` | `Record` (`.home_win`, `.draw`, `.away_win`) |
| `LUCE_NORM(worths)` | `IWheelMathEngine.NormalizeLuce` | `Vector` |
| `SOFTMAX(logits, [inv_temp: 1.0])` | `IWheelMathEngine.ComputeSoftmax` | `Vector` |
| `BRIER(prob, outcome)` | `IWheelMathEngine.ComputeBinaryBrierScore` | `Scalar` |
| `EFFECTIVE_QUOTE(bid, ask, fee_rate, [model: "Profit"])` | `IWheelMathEngine.ComputeEffectiveBidAsk` | `Record` |
| `IMPLIED_PROBS(bids, asks, ...)` | `IWheelMathEngine.ExtractImpliedProbabilities` | `Record` |
| `BAKER_MCHALE(mean, variance, net_ask)` | `IWheelMathEngine.ComputeBakerMcHaleShrinkage` | `Scalar` |
| `KELLY(probs, asks, [shrink: 1.0], ...)` | `IWheelMathEngine.OptimizeMultiOutcomeKelly` | `Record` |
| `ORDERED_PROBIT(latent, scale, cutpoints)` | `IWheelMathEngine.ComputeOrderedProbit` | `Vector` |
| `GAUSSIAN_BRACKETS(mean, sd, edges)` | `IWheelMathEngine.ComputeGaussianBrackets` | `Vector` |
| `STUDENT_T_BRACKETS(loc, scale, df, edges)` | `IWheelMathEngine.ComputeStudentTBrackets` | `Vector` |
| `GBM_BRACKETS(spot, drift, vol, horizon, edges)` | `IWheelMathEngine.ComputeGbmTerminalBrackets` | `Vector` |
| `SINGLE_BARRIER(spot, barrier, drift, vol, horizon)` | `IWheelMathEngine.ComputeSingleBarrierTouchProbability` | `Scalar` |
| `POISSON_BRACKETS(rate, upper_bounds)` | `IWheelMathEngine.ComputePoissonCountBrackets` | `Vector` |
| `WEIBULL_COND(elapsed, horizon, shape, scale)` | `IWheelMathEngine.ComputeWeibullConditionalCompletion` | `Scalar` |
| `VAR_CVAR(losses, [alpha: 0.95], [probs])` | `gravity_plan_eval_var_cvar` *(expose in `IPlanningMathEngine`)* | `Record` (`.alpha`, `.var`, `.cvar`, `.mean_loss`) |
| `BOX_PROJECT(raw, lower, upper, cost, budget)` | `gravity_plan_project_box_budget` *(expose in `IPlanningMathEngine`)* | `Record` (`.x`, `.total_spend`, `.multiplier`) |
| `EVPI_GATE(utilities, num_alts, num_scenarios, info_cost)` | `IPlanningMathEngine.EvaluateEvpiGate` | `Record` (`.evpi`, `.proceed`, `.best_prior`) |
| `SOBOL_NORMALS(samples, dims, [seed: 1])` | `IPlanningMathEngine.GenerateSobolNormals` | `Matrix` |

### Explicitly Excluded Spreadsheet Clutter
Do **not** port cell-grid or legacy-spreadsheet functions that have no meaning in Edgemont: `INDIRECT`, `OFFSET`, `ROW`, `COLUMN`, `ADDRESS`, `VLOOKUP`, `HLOOKUP`, `CELL`, `HYPERLINK`, `PIVOTBY`, `EUROCONVERT`, `AMORDEGRC`, `DB`/`DDB`/`SLN`/`SYD`, `ROMAN`/`ARABIC`, or 1900-leap-year date serial quirks.

---

## 5. Modular Monolith Placement & Layer 2 Data Resolver

### 5.1 New Bounded Context: `src/Modules/Workbench/`
To preserve Edgemont's strict compiler-enforced modular monolith boundaries:
- `src/Modules/Workbench/Edgemont.Modules.Workbench.Contracts/`
  - `IFormulaDatasetProvider` (implemented by owning modules—NOT by `Workbench` querying foreign tables).
  - `FormulaDatasetDescriptor`, `FormulaColumnDescriptor`, `FormulaFilterSpec`.
  - `IWorkbenchModule`, `EvaluateFormulaRequest`, `EvaluateFormulaResponse`, `SavedFormulaDto`.
- `src/Modules/Workbench/Edgemont.Modules.Workbench/`
  - References ONLY `Edgemont.SharedKernel`, `Edgemont.Planning.Native`, `Edgemont.Persistence` (for its own `workbench_saved_formulas` table), and `Edgemont.Modules.Workbench.Contracts`.
  - Contains `Language/` (Lexer, Parser, Ast, Diagnostics), `Evaluation/` (Evaluator, Value, Lifting, WorkBudget), `Catalog/` (`FnSpec`, Tier A–E handlers), and `Persistence/` (saved formulas repository).
- `tests/Edgemont.Modules.Workbench.Tests/` — xUnit v3 unit, oracle, fuzz, and security tests.
- Update `tests/Edgemont.Architecture.Tests/` to enforce that `Edgemont.Modules.Workbench` never references sibling implementation assemblies and no sibling module depends on `Workbench` implementation.

### 5.2 Allow-Listed Dataset Providers (Zero Cross-Module SQL)
Each owning module optionally registers an `IFormulaDatasetProvider` in `Edgemont.Host` (`IEnumerable<IFormulaDatasetProvider>` injected into `Workbench`):

| Dataset Name | Owning Module | Example Columns (`double[]`) | Allowed Filters |
| :--- | :--- | :--- | :--- |
| `Ledger` | `Ledger` | `Amount`, `Fee`, `RunningBalance` *(converted from minor units to USD)* | `strategy`, `last` |
| `Settlements` | `Settlements` | `NetPnl`, `Loss`, `Stake`, `BrierScore`, `LogLoss` | `strategy`, `domain`, `last` |
| `MarketEvents` | `MarketEvents` | `BestBid`, `BestAsk`, `Spread`, `ImpliedProb`, `Volume` | `strategy`, `domain`, `open_only`, `last` |
| `Playbooks` | `Playbooks` | `ForecastProb`, `Edge`, `RecommendedStake` | `strategy`, `domain`, `last` |

Every provider uses a **compile-time `switch`** mapping `(ColumnName, FilterKey)` to static parameterized SQL executed via `NpgsqlDataReader` inside a `READ ONLY` transaction with `statement_timeout` and `LIMIT @maxRows`. User input **never** enters SQL identifiers or clauses.

### 5.3 Saved Formulas Persistence (Optional Migration `0010`)
- File: `src/Edgemont.Persistence/Migrations/0010_workbench_saved_formulas.sql`
- Table: `workbench_saved_formulas` (`id uuid PRIMARY KEY DEFAULT uuidv7()`, `name text NOT NULL`, `description text NOT NULL DEFAULT ''`, `formula_text text NOT NULL`, `strategy_id uuid NULL`, `created_at timestamptz NOT NULL DEFAULT now()`, `updated_at timestamptz NOT NULL DEFAULT now()`).

---

## 6. Hypermedia UI Design (`ASP.NET Core MVC` + `htmx 4` + `Bootstrap 5.3`)

- **Route:** `/Workbench` (`WorkbenchController` in `src/Edgemont.Host/Controllers/WorkbenchController.cs`) plus Razor views under `src/Edgemont.Host/Views/Workbench/`.
- **Styling:** Strictly uses [PALETTE.md](PALETTE.md) tokens and Bootstrap 5.3 components.
- **htmx 4 Contract:**
  - Evaluation form uses `hx-post="/Workbench/Evaluate"`, `hx-target="#workbench-result"`, `hx-swap="innerMorph"`, `hx-disable` while in-flight, and `hx-sync="this:replace"`.
  - **`200 OK`:** returns `<hx-partial>` rendering the typed result (Scalar KPI card, Record key-value table, Vector summary stats + first 50 rows preview, plus execution time & row counts).
  - **`422 Unprocessable Entity` (`hx-status:422`):** returns an inline diagnostic partial highlighting the exact line/column caret and plain-English fix hint.
  - **Function Catalog Drawer:** searchable client/server-filtered list generated directly from `IReadOnlyList<FormulaFnSpec>`, with click-to-insert templates.
  - **Security:** All echoed formula text, saved names, and error snippets are Razor HTML-encoded and wrapped in `hx-ignore` so user text can never be interpreted as htmx attributes or script. Set `Vary: HX-Request` on full/partial endpoints.
- **UI Copy Hygiene:** Power Mode is an explicit opt-in expert workspace where formula identifiers (`PYTHAGOREAN_EXP`, `DIXON_COLES`, `NORM.DIST`) are user-authored DSL syntax; all surrounding labels, buttons, empty states, and error messages remain plain-English and never leak internal tech names (`Npgsql`, `PostgreSQL`, `htmx`, `wheel_math`, `gravity_planner`).

---

## 7. Phased Implementation Roadmap (Post-E2E Test)

Execute strictly in sequence. Each slice must pass the Exit Gate in Section 8 and a `.agents/skills/code-review/SKILL.md` review before starting the next.

### Slice W1 — Language Core (Lexer, Pratt Parser, AST & Diagnostics)
- **Deliverables:** `Edgemont.Modules.Workbench.Contracts`, `Edgemont.Modules.Workbench` (`Lexer`, `PrattParser`, `Ast`, `FormulaDiagnostic`), `Edgemont.Modules.Workbench.Tests`, `Edgemont.slnx` + `Edgemont.Architecture.Tests` updates.
- **Acceptance Criteria:**
  - Parses optional `=`, `let` bindings, operator precedence/associativity, postfix `%`, positional + named args, dotted function names (`STDEV.S`, `NORM.DIST`), `.field` access, array literals, and `Dataset.Column[filters]`.
  - Rejects malformed syntax, oversized inputs, and excessive AST depth with exact line/column spans.
  - 100% deterministic pure unit tests in xUnit v3.

### Slice W2 — Value Model, Evaluator, `FnSpec` Registry, Auto-Lifting & Tiers A/B/D
- **Deliverables:** `FormulaValue`, `FormulaEvaluator`, `WorkBudget`, `FormulaLift`, `FormulaRegistry`, and Tier A (Core Math/Logic), Tier B (Stats/Regression/ETS/Dynamic Arrays with `TensorPrimitives`), and Tier D (Financial) implementations.
- **Acceptance Criteria:**
  - Scalar-to-vector auto-lifting works seamlessly across all scalar functions; mismatched shapes return `ERR_SHAPE_MISMATCH`.
  - Work budget terminates runaway expressions (`SEQUENCE`/`MAP`) cleanly without throwing.
  - Oracle tests validate numerical outputs against `refs/rust/functions` test vectors and hand-verified edge cases.

### Slice W3 — Tier C Distributions & Tier E Native Engine Bindings
- **Deliverables:**
  - Expose `ComputePythagenpatExponent` (already in `wheel_math`), `EvaluateVarCvar`, and `ProjectBoxBudget` (already in `gravity_planner`) on `IWheelMathEngine` / `IPlanningMathEngine`.
  - Add Tier C probability distributions (recommended: thin Boost.Math C ABI in `native/wheel_math/include/wheel_math/distributions.h` + `WheelMathEngine.cs`, verified under CTest Debug + ASan/UBSan).
  - Register all Tier C & Tier E functions in `FormulaRegistry` with named args and structured `Record` outputs.
- **Acceptance Criteria:**
  - Composed end-to-end formulas (`PYTHAGOREAN_EXP` → `LOG5` → `KELLY`, `DIXON_COLES(...).home_win`, `VAR_CVAR(losses, alpha: 0.95).cvar`, `NORM.INV(0.95)`) pass exact numerical tolerance tests and concurrent thread-safety tests.

### Slice W4 — Layer 2 Data Resolver (`IFormulaDatasetProvider`) & Saved Formulas
- **Deliverables:**
  - `IFormulaDatasetProvider` implementations in `Ledger`, `Settlements`, `MarketEvents`, and `Playbooks` wired in `Edgemont.Host`.
  - `0010_workbench_saved_formulas.sql` migration + CRUD repository in `Edgemont.Modules.Workbench`.
- **Acceptance Criteria:**
  - Zero cross-module SQL queries (verified by `Edgemont.Architecture.Tests`).
  - `Money` minor-unit → major-unit scaling verified; `READ ONLY` tx + row cap + timeout enforced.
  - Automated SQL-injection negative tests confirm unknown dataset/column/filter names are rejected before any DB call.

### Slice W5 — ASP.NET Core MVC + htmx 4 Power Mode Workbench UI
- **Deliverables:** `WorkbenchController`, Razor views/partials (`Index.cshtml`, `_ResultPartial.cshtml`, `_ErrorPartial.cshtml`, `_CatalogPartial.cshtml`, `_SavedListPartial.cshtml`), navigation link in `_Layout.cshtml`.
- **Acceptance Criteria:**
  - `200` `<hx-partial>` result rendering for Scalar, Vector, Matrix, and Record outputs; `422` inline caret diagnostics; searchable function catalog; save/load/delete custom formulas.
  - XSS & CSP verification tests (`hx-ignore` on echoed formula text, anti-forgery token enforced).

### Slice W6 — Hardening, Stress Testing & Final Code Review Gate
- **Deliverables:** Parser fuzzing / adversarial DoS tests, parallel HTTP evaluation stress tests, full documentation pass (`CS1591` XML docs, Razor top-of-file contracts, SQL migration header), and `.agents/skills/code-review/SKILL.md` sign-off.

---

## 8. Mandatory Verification & Exit Gate Commands

Every slice MUST pass all applicable commands cleanly with zero warnings and zero test failures:

```sh
# 1. Native C++23 gates (required for Slice W3 and any native/ changes)
(cd native/engine && cmake --preset dev-debug && cmake --build --preset dev-debug && ctest --preset dev-debug --output-on-failure)
(cd native/engine && cmake --preset dev-san && cmake --build --preset dev-san && ctest --preset dev-san --output-on-failure)
(cd native/wheel_math && cmake --preset debug && cmake --build --preset debug && ctest --preset debug --output-on-failure)
(cd native/wheel_math && cmake --preset asan-ubsan && cmake --build --preset asan-ubsan && ctest --preset asan-ubsan --output-on-failure)

# 2. .NET 10 Modular Monolith build, xUnit v3 tests, and formatting gate (required on every slice)
dotnet build Edgemont.slnx
dotnet test --solution Edgemont.slnx
dotnet format Edgemont.slnx --verify-no-changes
```
