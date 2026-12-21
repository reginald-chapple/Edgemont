---
name: postgresql-query-planning-and-performance
description: >-
  Guides PostgreSQL 19 query plan analysis, planner statistics, parallel query,
  JIT, plan stabilization, and workload triage: EXPLAIN (ANALYZE, BUFFERS, WAL,
  IO, SETTINGS) with PG 19 async IO metrics, WAL full-page write bytes, and
  Memoize estimates; PG 19 pg_overexplain (DEBUG, RANGE_TABLE); CREATE
  STATISTICS multivariate/expression stats; parallel query & JIT tuning; PG 19
  pg_plan_advice and pg_stash_advice; and pg_stat_statements + auto_explain
  triage. Use when tuning slow SQL queries or stabilizing execution plans.
---

# PostgreSQL 19 Query Planning, `EXPLAIN` & Performance Tuning

Authoritative query-optimization, plan-reading, statistics, parallelism, and plan-advice guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 14 Performance Tips*, *Ch. 15 Parallel Query*, *Ch. 30 JIT*, *Ch. 69 How the Planner Uses Statistics*, and *Appendix F `pg_plan_advice`/`pg_stash_advice`/`pg_overexplain`/`pg_stat_statements`/`auto_explain`/`pg_prewarm`*).

> **Scope Distinction:** Use **`postgresql-query-planning-and-performance`** for `EXPLAIN`, row-estimation diagnostics, `CREATE STATISTICS`, cost/parallel/JIT tuning, PG 19 `pg_plan_advice` / `pg_stash_advice`, and `pg_stat_statements` / `auto_explain`. Use **`postgresql-indexing-and-search`** for choosing and building indexes; **`postgresql-queries-and-dml`** for rewriting SQL/CTEs/pagination; **`postgresql-server-configuration-and-maintenance`** for global memory/WAL/autovacuum/AIO server tuning; and **`postgresql-monitoring-and-troubleshooting`** for live lock/wait-event diagnostics.

## High-Priority Query Performance Rules

### 1. Always Diagnose with `EXPLAIN (ANALYZE, BUFFERS, ...)` (Ch. 14.1, Appendix E.1)
- **Never tune from `EXPLAIN` alone—include `ANALYZE, BUFFERS, SETTINGS` (and `IO, WAL` in PG 19):**
  - `BUFFERS` reveals actual work (`shared hit`, `shared read`, `temp read/written` disk spills) regardless of cache warmth.
  - **PG 19 `IO` option:** `EXPLAIN (ANALYZE, IO)` reports asynchronous I/O activity directly per plan node!
  - **PG 19 `WAL` option:** `EXPLAIN (ANALYZE, WAL)` now includes **WAL full-page write (FPW) bytes** alongside records and total bytes.
  - **PG 19 `Memoize` estimates:** `EXPLAIN` displays estimated cache hits/lookups for `Memoize` nodes so you can see why the planner chose (or skipped) memoization.
  - **PG 19 `pg_overexplain`:** Load `pg_overexplain` to unlock `EXPLAIN (DEBUG)` and `EXPLAIN (RANGE_TABLE)` for deep planner diagnostics.
- **Wrap write statements in `BEGIN; EXPLAIN (ANALYZE, BUFFERS) ...; ROLLBACK;`** so test runs don't persist mutations.

### 2. Fix Bad Plans at the Root Cause: Statistics & Cost Model (Ch. 14.2, Ch. 69)
- **Compare `rows=` (estimated) vs. `actual rows=` first:** Order-of-magnitude mismatches (e.g., est 10 vs. actual 500,000) cause catastrophic Nested Loops or undersized Hash Joins.
- **Create multivariate statistics (`CREATE STATISTICS`) for correlated columns:** PostgreSQL assumes column independence by default (`P(A AND B) = P(A) * P(B)`). For correlated pairs like `(city, postal_code)` or `(country, currency)`, add `CREATE STATISTICS ... (dependencies, ndistinct, mcv) ON col1, col2 FROM tbl;` and run `ANALYZE`.
- **Calibrate cost parameters for SSD/NVMe storage:** Default `random_page_cost = 4.0` assumes spinning disks! On SSD/NVMe, set `random_page_cost = 1.1` and `effective_cache_size` to ~50–75% of system RAM so the planner doesn't undervalue index scans.

### 3. Parallel Query & JIT Discipline (Ch. 15, Ch. 30)
- **Mark custom functions `PARALLEL SAFE` when appropriate:** Any `PARALLEL UNSAFE` function (the default for `CREATE FUNCTION`!) disables parallel plans for the entire query.
- **Watch JIT latency on OLTP:** LLVM JIT (`jit = on`, `jit_above_cost = 100000`) speeds up large analytical scans/aggregations, but can add tens of milliseconds of compile overhead to medium-cost OLTP queries with many expressions or partitions. Check `JIT: Timing` in `EXPLAIN (ANALYZE)` and raise `jit_above_cost` (or disable `jit` for OLTP roles) if compilation dominates runtime.

### 4. PG 19 Plan Stabilization (`pg_plan_advice` & `pg_stash_advice`)
- **Treat plan advice as a surgical escape hatch, not a default:** Fix indexes, queries, and statistics first—constraining the planner prevents it from adapting as data grows.
- **Capture, trim, and stash minimally:** Run `EXPLAIN (VERBOSE, PLAN_ADVICE)` to obtain the `Query Identifier` and generated advice tags (`JOIN_ORDER`, `HASH_JOIN`, `INDEX_SCAN`, `NO_GATHER`), trim the advice to *only* the specific decision that needs pinning, and store it per `query_id` with `pg_stash_advice` (`pg_create_advice_stash` + `pg_set_stashed_advice`).

## Quick Diagnostic Commands

```sql
-- 1. Full PG 19 diagnostic plan (safe for SELECT; wrap DML in BEGIN ... ROLLBACK)
EXPLAIN (ANALYZE, BUFFERS, IO, WAL, SETTINGS, VERBOSE)
SELECT ...;

-- 2. Top 10 queries by total execution time in pg_stat_statements
SELECT queryid, calls, round(total_exec_time::numeric, 1) AS total_ms,
       round(mean_exec_time::numeric, 2) AS mean_ms,
       shared_blks_read, temp_blks_written, left(query, 100) AS sql
FROM pg_stat_statements
ORDER BY total_exec_time DESC
LIMIT 10;
```

## References
- [Reading `EXPLAIN (ANALYZE, BUFFERS, IO, WAL)` & `pg_overexplain`](./references/explain-analyze-and-plan-reading.md) — Interpreting scan/join/sort/hash/memoize nodes, PG 19 `IO` & WAL FPW metrics, `pg_overexplain`, and buffer/spill diagnosis.
- [Planner Statistics, Cost Calibration, Parallel Query & JIT](./references/planner-statistics-parallelism-and-jit.md) — `CREATE STATISTICS` (`mcv`/`dependencies`/`ndistinct`/expressions), `work_mem`/`random_page_cost`, parallel query safety, JIT tuning, and fast bulk loading.
- [PG 19 `pg_plan_advice`, `pg_stash_advice` & Workload Triage](./references/plan-advice-and-workload-triage.md) — Generating/trimming/applying plan advice, shared-memory advice stashes & persistence, `pg_stat_statements`, `auto_explain`, and `pg_prewarm`.
