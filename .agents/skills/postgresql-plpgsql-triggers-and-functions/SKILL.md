---
name: postgresql-plpgsql-triggers-and-functions
description: >-
  Guides PostgreSQL 19 server-side SQL/PL/pgSQL functions, procedures, triggers,
  event triggers, and LISTEN/NOTIFY: SQL function inlining vs PL/pgSQL,
  IMMUTABLE/STABLE/VOLATILE & PARALLEL SAFE markings, EXCEPTION subtransaction
  XID hazards, format('%I') + EXECUTE USING SQL-injection defense, BEFORE/AFTER
  row/statement/transition-table/constraint triggers, pg_trigger_depth(),
  DDL auditing via event triggers (incl. PG 19 PL/Python), and transactional
  LISTEN/NOTIFY. Use when writing stored functions, procedures, or triggers.
---

# PostgreSQL 19 PL/pgSQL, Functions, Triggers & Event Triggers

Authoritative server-side programming guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 36 Extending SQL*, *Ch. 37 Triggers*, *Ch. 38 Event Triggers*, *Ch. 41 PL/pgSQL*, and *Appendix F `tcn`/`tablefunc`*).

> **Scope Distinction:** Use **`postgresql-plpgsql-triggers-and-functions`** for `CREATE FUNCTION`/`PROCEDURE`, PL/pgSQL control flow, dynamic SQL, row/statement/event triggers, and `LISTEN`/`NOTIFY`. Use **`postgresql-security-and-auth`** for `SECURITY DEFINER` `search_path` hardening; **`postgresql-fdw-and-extensions`** for C extensions, SPI, background workers, and FDWs; **`postgresql-concurrency-and-mvcc`** for MVCC and subtransaction contention; and **`postgresql-queries-and-dml`** for pure SQL alternatives.

## High-Priority Server-Side Programming Rules

### 1. Function Volatility, Inlining & Parallel Safety (Ch. 36, Ch. 41)
- **Prefer pure `LANGUAGE sql` over `LANGUAGE plpgsql` for simple expressions and queries:** Simple non-`SECURITY DEFINER` `LANGUAGE sql` functions are **inlined** into the caller's query plan—enabling index usage, predicate pushdown, and zero PL/pgSQL interpreter overhead.
- **Always declare accurate volatility (`IMMUTABLE` / `STABLE` / `VOLATILE`) and `PARALLEL SAFE`:** `CREATE FUNCTION` defaults to `VOLATILE PARALLEL UNSAFE`, which prevents index usage, generated-column usage, and disables parallel query for the entire calling query!
  - `IMMUTABLE`: Same inputs always produce the exact same output, never reads tables/GUCs.
  - `STABLE`: Does not modify the database and returns consistent results within a single scan (e.g., `now()`, table lookups).
  - `VOLATILE`: Modifies data or can return different results within the same statement (`random()`, `nextval()`).
- **Use `PROCEDURE` (`CALL`) when you need explicit `COMMIT`/`ROLLBACK` between batches:** Functions always execute inside the caller's single transaction; procedures can commit iteratively (e.g., batch backfills).

### 2. Dynamic SQL & `EXCEPTION` Safety (Ch. 41.5–41.6)
- **Never concatenate untrusted input into `EXECUTE` strings:** Always pass values via `USING` parameters (`EXECUTE '...' USING p_id`) and quote dynamic identifiers/literals exclusively with `format('%I', tbl)` / `format('%L', val)` (or `quote_ident`/`quote_literal`).
- **Never wrap tight loops in `BEGIN ... EXCEPTION`:** Every PL/pgSQL `EXCEPTION` block opens an internal **subtransaction** (`SAVEPOINT`). Inside high-concurrency loops, >64 active subtransactions overflow `PGPROC` into `pg_subtrans`, causing severe cluster-wide `SubtransSLRU` stalls! Prefer `INSERT ... ON CONFLICT`, `NULLIF`, or pre-validation instead.

### 3. Triggers, Transition Tables & Event Triggers (Ch. 37–38)
- **Use `WHEN (...)` clauses on triggers to skip unnecessary invocations:** Filtering `WHEN (OLD.status IS DISTINCT FROM NEW.status)` avoids firing the trigger function at all on unrelated updates.
- **Prefer `AFTER ... FOR EACH STATEMENT` with `REFERENCING NEW TABLE AS ...` transition tables** for bulk audit logging or materialized summary updates—runs once per statement instead of once per row!
- **Guard recursive triggers with `pg_trigger_depth()`** and remember `LISTEN`/`NOTIFY` payloads are **transactional** (delivered only on `COMMIT`, capped at 8,000 bytes, deduplicated per channel+payload within a transaction).
- **Audit or block dangerous DDL with Event Triggers** (`ddl_command_start`, `ddl_command_end`, `sql_drop`, `table_rewrite`; PG 19 also allows writing event triggers in PL/Python).

## Quick Verification & Pattern SQL

```sql
-- Safe dynamic SQL + explicit volatility + search_path pinning
CREATE OR REPLACE FUNCTION app.count_rows(p_table regclass, p_min_id bigint)
RETURNS bigint
LANGUAGE plpgsql
STABLE PARALLEL SAFE
SET search_path = pg_catalog
AS $$
DECLARE
    v_cnt bigint;
BEGIN
    EXECUTE format('SELECT count(*) FROM %s WHERE id >= $1', p_table)
       INTO v_cnt
      USING p_min_id;
    RETURN v_cnt;
END;
$$;
```

## References
- [SQL & PL/pgSQL Functions, Procedures, Dynamic SQL & `EXCEPTION` Hazards](./references/sql-and-plpgsql-functions.md) — Inlining, volatility/parallel safety, `PROCEDURE` batch commits, `format('%I')` + `EXECUTE USING`, `GET DIAGNOSTICS`, and `EXCEPTION` XID burn.
- [Row, Statement, Constraint & Transition-Table Triggers](./references/triggers-and-transition-tables.md) — `BEFORE` vs `AFTER`, `WHEN` guards, `REFERENCING OLD/NEW TABLE`, `INSTEAD OF` view triggers, `CONSTRAINT TRIGGER`, and `pg_trigger_depth()`.
- [Event Triggers, Transactional `LISTEN`/`NOTIFY` & `tablefunc`](./references/event-triggers-and-listen-notify.md) — DDL governance (`ddl_command_end`/`table_rewrite`), PG 19 PL/Python event triggers, `pg_notify()` rules, `tcn`, and `crosstab`.
