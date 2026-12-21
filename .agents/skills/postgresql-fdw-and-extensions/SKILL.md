---
name: postgresql-fdw-and-extensions
description: >-
  Guides PostgreSQL 19 Foreign Data Wrappers (postgres_fdw, file_fdw),
  extension packaging, and C-level server extensibility: postgres_fdw pushdown,
  batch_size/fetch_size/async_capable, PG 19 READ ONLY/DEFERRABLE transaction
  propagation, CREATE FOREIGN DATA WRAPPER CONNECTION, PGXS/control files &
  upgrade scripts, PG 19 pg_available_extensions.location, SPI, background
  workers (incl. PG 19 DB-op termination), PG 19 ShmemRequestStruct(), and
  planner/index-AM hooks. Use when federating databases or building extensions.
---

# PostgreSQL 19 Foreign Data Wrappers & Server Extensions

Authoritative FDW, extension-packaging, and C-extensibility guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 36 Extending SQL*, *Ch. 45 SPI*, *Ch. 46 Background Workers*, *Ch. 58 Writing a Foreign Data Wrapper*, *Appendix E.1 Release 19*, and *Appendix F `postgres_fdw`/`file_fdw`/`dblink`*).

> **Scope Distinction:** Use **`postgresql-fdw-and-extensions`** for `postgres_fdw`/`file_fdw`, extension `.control`/SQL packaging, SPI, background workers, and C hooks. Use **`postgresql-plpgsql-triggers-and-functions`** for SQL/PL/pgSQL functions and triggers; **`postgresql-query-planning-and-performance`** for `EXPLAIN (VERBOSE)` remote-SQL inspection and `FOREIGN_JOIN` plan advice; and **`postgresql-security-and-auth`** for OAuth validator modules (Ch. 50) and credential security.

## High-Priority FDW & Extension Rules

### 1. `postgres_fdw` Pushdown, Batching & PG 19 Semantics (Appendix F.40)
- **Prefer `postgres_fdw` over `dblink`:** `postgres_fdw` integrates with the optimizer (pushing `WHERE`, `JOIN`, `ORDER BY`, `LIMIT`, and aggregates to the remote server) and participates in local transaction boundaries cleanly.
- **Tune round-trips explicitly:** Default `fetch_size = 100` and `batch_size = 1` are conservative! Raise `fetch_size` (e.g., `1000`–`10000`) for bulk reads, set `batch_size` (e.g., `100`–`500`) for bulk inserts, and enable `async_capable = 'true'` on partitioned foreign tables so shards query in parallel.
- **Verify pushdown with `EXPLAIN (VERBOSE)`:** Look at the `Remote SQL:` line to confirm filters, joins, and aggregates are actually pushed down (non-built-in functions are **not** pushed down unless listed in `extensions`).
- **PG 19 `READ ONLY` / `DEFERRABLE` propagation:** Local `READ ONLY` and `DEFERRABLE` transaction states now propagate to `postgres_fdw` remote sessions—so `READ ONLY` transactions can no longer accidentally mutate remote tables via `postgres_fdw`!

### 2. Extension Packaging & Lifecycle (Ch. 36.17)
- **Ship idempotent versioned upgrade scripts (`ext--1.0--1.1.sql`):** Never force users to `DROP EXTENSION ... CASCADE` (which destroys dependent tables and columns!).
- **Use `@extschema@` carefully and mark pure SQL extensions `trusted = true`** only when non-superusers cannot escalate privileges through them.
- **PG 19 extension metadata & DDL:** `pg_available_extensions` and `pg_available_extension_versions` now expose a **`location`** column showing the filesystem directory; `CREATE AGGREGATE` adds a **`SUPPORT`** clause for planner optimization; `CREATE FOREIGN DATA WRAPPER` adds a **`CONNECTION`** clause for subscription connection parameter callbacks.

### 3. C Extensions, SPI, Background Workers & PG 19 ABI Changes (Ch. 45–46, Ch. 58, Appendix E.1)
- **Build against C11 in PostgreSQL 19** (upgraded from C99).
- **Use PG 19's updated extension APIs:**
  - `ShmemRequestStruct()` simplifies shared-memory registration (replaces boilerplate `ShmemInitStruct`/`ShmemInitHash`).
  - `build_simple_rel_hook` replaces removed `get_relation_info_hook`; new hooks include `planner_setup_hook`, `planner_shutdown_hook`, `joinrel_setup_hook`, and `join_path_setup_hook`.
  - Index AM handlers must return a **static `IndexAmRoutines`** structure rather than a dynamically allocated one.
  - Background workers can now opt into automatic termination before database-level operations (`DROP DATABASE`, `CREATE DATABASE ... TEMPLATE`).

## Quick Verification SQL

```sql
-- 1. Verify postgres_fdw remote pushdown (inspect the 'Remote SQL:' line)
EXPLAIN (VERBOSE)
SELECT o.id, c.name
FROM remote_orders o JOIN remote_customers c ON o.customer_id = c.id
WHERE o.created_at >= now() - interval '7 days';

-- 2. Inspect installed & available extensions (incl. PG 19 location column)
SELECT name, default_version, installed_version, location
FROM pg_available_extensions
WHERE installed_version IS NOT NULL;
```

## References
- [`postgres_fdw`, Pushdown Tuning, `file_fdw` & `dblink`](./references/postgres-fdw-and-federation.md) — Server/user mapping setup, pushdown rules, `fetch_size`/`batch_size`/`async_capable`, `use_remote_estimate`, and PG 19 `READ ONLY` propagation.
- [Extension Packaging, `.control` Files, Upgrade Scripts & PGXS](./references/extension-packaging-and-lifecycle.md) — Directory layout, `trusted`/`relocatable`, `@extschema@`, `CREATE AGGREGATE ... SUPPORT`, and `pg_available_extensions.location`.
- [C Extensibility: SPI, Background Workers, Shared Memory & PG 19 Hooks](./references/c-extensibility-spi-bgworkers-and-hooks.md) — C11, SPI lifecycle, background workers, PG 19 `ShmemRequestStruct()`, planner hooks, static `IndexAmRoutines`, and custom FDW basics.
