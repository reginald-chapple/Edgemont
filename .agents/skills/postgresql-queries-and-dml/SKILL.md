---
name: postgresql-queries-and-dml
description: >-
  Guides PostgreSQL 19 SQL queries, DML, upserts, MERGE, CTEs, window functions,
  bulk COPY, and SQL syntax/type resolution: PG 19 INSERT ... ON CONFLICT DO
  SELECT [FOR UPDATE/SHARE] RETURNING, RETURNING WITH (OLD/NEW AS ...), MERGE,
  PG 19 COPY TO FORMAT json / FORCE_ARRAY / ON_ERROR SET_NULL / partitioned
  COPY TO, PG 19 window IGNORE NULLS / RESPECT NULLS, MATERIALIZED vs NOT
  MATERIALIZED CTEs, WITH RECURSIVE SEARCH/CYCLE, LATERAL, GROUPING SETS,
  keyset pagination, and PG 19 forced standard_conforming_strings. Use when
  writing complex SQL queries, upserts, bulk loads, or debugging SQL semantics.
---

# PostgreSQL 19 Queries, DML, CTEs & Bulk `COPY`

Authoritative SQL query, DML, window-function, CTE, and `COPY` guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 4 SQL Syntax*, *Ch. 6 Data Manipulation*, *Ch. 7 Queries*, *Ch. 9 Functions & Operators*, *Ch. 10 Type Conversion*, and *Part VI `INSERT`/`MERGE`/`COPY`*).

> **Scope Distinction:** Use **`postgresql-queries-and-dml`** for `SELECT`, joins, CTEs, window functions, `INSERT`/`UPDATE`/`DELETE`/`MERGE`, `RETURNING`, `COPY`, and SQL syntax/type resolution. Use **`postgresql-data-types-and-json`** for `jsonb`/SQL-JSON, ranges, arrays, and scalar types; **`postgresql-schema-and-ddl`** for DDL and partitioning; **`postgresql-query-planning-and-performance`** for `EXPLAIN (ANALYZE, IO, WAL)` and optimizer tuning; and **`postgresql-concurrency-and-mvcc`** for isolation levels and row locks.

## High-Priority Query & DML Rules

### 1. Upserts, `MERGE` & `RETURNING old/new` (Ch. 6, Part VI)
- **Use PG 19 `INSERT ... ON CONFLICT DO SELECT` for "get-or-create" without write amplification:** Previously, returning an existing row on conflict required a dummy `DO UPDATE SET id = EXCLUDED.id` (generating dead tuples, WAL, and firing `UPDATE` triggers). PG 19 adds `ON CONFLICT (...) DO SELECT [FOR UPDATE | NO KEY UPDATE | SHARE | KEY SHARE] [WHERE ...] RETURNING ...`.
- **Use `RETURNING old.col, new.col` to audit deltas in one round-trip:** Supported across `INSERT`, `UPDATE`, `DELETE`, and `MERGE` (use `RETURNING WITH (OLD AS o, NEW AS n)` if the target table has columns named `old` or `new`). In `ON CONFLICT DO SELECT/UPDATE`, `old` is populated for conflicting rows.
- **Choose `MERGE` for multi-branch set synchronization:** Use `MERGE` when syncing a staging/source dataset with `WHEN MATCHED`, `WHEN NOT MATCHED BY TARGET`, and `WHEN NOT MATCHED BY SOURCE` branches. Unlike `ON CONFLICT`, `MERGE` is **not** immune to concurrent insert races without `SERIALIZABLE` or external locking.

### 2. Bulk `COPY` & PG 19 Enhancements (Part VI `COPY`)
- **Prefer `COPY` over row-by-row `INSERT` for bulk ingestion/export:** Orders of magnitude faster with minimal parse/plan overhead.
- **Use PG 19 `COPY` options cleanly:**
  - `COPY ... FROM ... WITH (ON_ERROR set_null, LOG_VERBOSITY verbose)` coerces malformed column inputs to `NULL` instead of aborting the whole load (or `ON_ERROR ignore` to skip bad rows).
  - `COPY ... FROM ... WITH (HEADER 3)` skips multiple header lines (previously only 1).
  - `COPY partitioned_table TO STDOUT WITH (FORMAT json, FORCE_ARRAY)` exports partitioned tables directly and natively emits JSON / a single JSON array.
  - System columns (`ctid`, `xmin`, etc.) are disallowed in `COPY FROM ... WHERE` in PG 19.

### 3. CTEs, Window Functions & Anti-Patterns (Ch. 7, Ch. 9.22)
- **Understand CTE materialization defaults:** Non-recursive CTEs referenced once without side effects are **inlined** (`NOT MATERIALIZED`) by default so outer predicates push down into the CTE. Add `AS MATERIALIZED (...)` only when intentionally preventing predicate pushdown or avoiding repeated volatile/expensive evaluation. Data-modifying CTEs (`INSERT`/`UPDATE`/`DELETE` in `WITH`) always execute to completion against the same snapshot.
- **PG 19 `IGNORE NULLS` / `RESPECT NULLS` on window functions:** `lead()`, `lag()`, `first_value()`, `last_value()`, and `nth_value()` natively support `IGNORE NULLS` (e.g., carry-forward last non-null value without complex `COUNT` island hacks).
- **Avoid `OFFSET` on deep pagination & `NOT IN` with nullable subqueries:** Use keyset (seek) pagination `WHERE (created_at, id) < ($1, $2) ORDER BY created_at DESC, id DESC LIMIT 50`. Prefer `NOT EXISTS` over `NOT IN` when the subquery column can be `NULL` (PG 19 converts `NOT IN` to an efficient `ANTI JOIN` only when it can prove no `NULL`s are present).

### 4. SQL Syntax & Type Resolution Traps (Ch. 4, Ch. 10)
- **`standard_conforming_strings` is always `on` in PG 19:** Backslashes in `'...'` are strictly literal; use `E'...\n'` only when C-style escapes are intended.
- **Never compare nullable values with `=` / `<>` when `NULL = NULL` should be true:** Use `IS NOT DISTINCT FROM` / `IS DISTINCT FROM` (note: index usability differs from `=`, so check plans on hot columns).
- **Always supply explicit types on `NULL` or polymorphic literals in `UNION`/`VALUES`:** Prevents unexpected `text` fallback or `could not determine polymorphic type` errors.

## Quick Verification Patterns

```sql
-- 1. PG 19 race-free get-or-create with row lock and old/new distinction
INSERT INTO tags (name) VALUES ('postgres')
ON CONFLICT (name) DO SELECT FOR KEY SHARE
RETURNING id, name, (old.id IS NULL) AS was_inserted;

-- 2. PG 19 carry-forward last non-null reading with IGNORE NULLS
SELECT ts, sensor_id,
       coalesce(reading, lag(reading) IGNORE NULLS OVER (PARTITION BY sensor_id ORDER BY ts)) AS filled
FROM sensor_readings;
```

## References
- [DML, `ON CONFLICT DO SELECT`, `MERGE`, `RETURNING` & `COPY`](./references/dml-upsert-merge-and-returning.md) — PG 19 `DO SELECT` semantics, `OLD`/`NEW` `RETURNING`, `MERGE` concurrency caveats, writable CTE snapshots, and PG 19 `COPY` options.
- [CTEs, Joins, Grouping Sets, Window Functions & Pagination](./references/ctes-joins-grouping-and-windows.md) — `MATERIALIZED` vs inlining, `WITH RECURSIVE` `SEARCH`/`CYCLE`, `LATERAL`, `GROUPING SETS`/`CUBE`/`ROLLUP`, `IGNORE NULLS`, `DISTINCT ON`, and keyset pagination.
- [SQL Lexical Syntax, `NULL` Logic & Type Conversion](./references/sql-syntax-and-type-resolution.md) — `standard_conforming_strings` (PG 19), dollar quoting, identifier folding, three-valued logic, and operator/function/`UNION` type resolution rules.
