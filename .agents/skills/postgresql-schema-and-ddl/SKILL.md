---
name: postgresql-schema-and-ddl
description: >-
  Guides PostgreSQL 19 table design, DDL, constraints, generated columns,
  temporal tables, declarative partitioning, views, and safe online schema
  migrations: GENERATED ALWAYS AS IDENTITY over serial, VIRTUAL (PG 19 default)
  vs STORED generated columns, NOT VALID + VALIDATE CONSTRAINT, PG 19 ALTER
  CONSTRAINT [NOT] ENFORCED on CHECK, temporal PRIMARY KEY/UNIQUE (WITHOUT
  OVERLAPS) and FOREIGN KEY (PERIOD), RANGE/LIST/HASH partitioning with
  CONCURRENTLY detach, lock-safe ALTER TABLE migrations, and search_path
  hygiene. Use when designing schemas, writing DDL, or planning migrations.
---

# PostgreSQL 19 Schema Design, DDL & Partitioning

Authoritative schema-design, DDL, constraint, temporal-table, and partitioning guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5 Data Definition*, *Ch. 22 Managing Databases*, *Ch. 35 Information Schema*, and *Part VI SQL Commands*).

> **Scope Distinction:** Use **`postgresql-schema-and-ddl`** for tables, columns, constraints, generated columns, temporal tables, partitioning, views, schemas, and online DDL. Use **`postgresql-data-types-and-json`** for column type selection (`numeric`, `timestamptz`, `jsonb`, `uuid`, ranges); **`postgresql-indexing-and-search`** for index access methods and full-text search; **`postgresql-concurrency-and-mvcc`** for MVCC isolation and locking semantics; **`postgresql-security-and-auth`** for roles, `GRANT`/`REVOKE`, and Row-Level Security (RLS); and **`postgresql-server-configuration-and-maintenance`** for `REPACK (CONCURRENTLY)` and autovacuum.

## High-Priority Schema & DDL Rules

### 1. Identity Columns, Defaults & Generated Columns (Ch. 5.2–5.4)
- **Prefer SQL-standard `GENERATED ALWAYS AS IDENTITY` over `serial`/`bigserial`:** Identity columns enforce `NOT NULL`, avoid accidental manual overrides (unless `OVERRIDING SYSTEM VALUE` is explicitly stated), and integrate cleanly with `ALTER TABLE` and declarative partitioning.
- **Generated columns default to `VIRTUAL` in PostgreSQL 19:** `GENERATED ALWAYS AS (expr)` creates a **virtual** column (computed on read, zero disk storage) unless `STORED` is explicitly written. Virtual generated columns can only call built-in immutable functions/types (no UDTs/UDFs) and cannot be indexed directly; use `STORED` when you need an index or user-defined function.
- **PG 19 virtual column evolution:** `ALTER TABLE ... ALTER COLUMN ... SET EXPRESSION` works on virtual generated columns even when `CHECK` constraints reference them.

### 2. Constraints, Validation & Temporal Tables (Ch. 5.5, 5.7)
- **Add constraints without long table locks:** On live tables, add `CHECK` or `FOREIGN KEY` constraints with `NOT VALID` (brief `SHARE UPDATE EXCLUSIVE` or `SHARE ROW EXCLUSIVE`), then run `ALTER TABLE ... VALIDATE CONSTRAINT ...` (takes only `SHARE UPDATE EXCLUSIVE`, allowing reads and writes).
- **PG 19 `CHECK` enforcement toggle:** `ALTER TABLE ... ALTER CONSTRAINT name [NOT] ENFORCED` now supports `CHECK` constraints as well as foreign keys, enabling staged rollouts.
- **Use native Temporal Tables (`WITHOUT OVERLAPS` / `PERIOD`) for application-time history:** Declare `PRIMARY KEY (entity_id, valid_at WITHOUT OVERLAPS)` or `UNIQUE (entity_id, valid_at WITHOUT OVERLAPS)` on range/multirange columns (implicitly `NOT NULL` and forbids `'empty'` ranges; requires `btree_gist` for scalar + range keys). Reference them with `FOREIGN KEY (entity_id, PERIOD valid_at) REFERENCES parent (entity_id, PERIOD valid_at)`.
- **PG 19 `CREATE SCHEMA` forward FK references:** Tables declared inside a single `CREATE SCHEMA` statement can now reference foreign keys of tables defined later in the same `CREATE SCHEMA` block.

### 3. Declarative Partitioning (Ch. 5.13)
- **Every `PRIMARY KEY` / `UNIQUE` / `EXCLUDE` constraint on a partitioned table MUST include all partition key columns:** PostgreSQL enforces uniqueness per partition; global cross-partition uniqueness is not built-in.
- **Keep partition counts reasonable and align queries with the partition key:** Enable partition pruning by filtering directly on the partition key without wrapping it in non-monotonic functions. Always create a `DEFAULT` partition cautiously—attaching a new partition later requires scanning the `DEFAULT` partition to prove no conflicting rows exist.
- **Detach partitions online:** Use `ALTER TABLE parent DETACH PARTITION child CONCURRENTLY` to avoid `ACCESS EXCLUSIVE` blocking on the parent.

### 4. Online DDL, Views & Schema Hygiene (Ch. 5.8, 5.11)
- **Always set `lock_timeout` before DDL in production:** An `ALTER TABLE` waiting for `ACCESS EXCLUSIVE` queues behind long queries and blocks every subsequent `SELECT` behind it. Set `SET LOCAL lock_timeout = '2s';` and retry on timeout.
- **Know what rewrites vs. metadata-only:** Adding a nullable column or a column with a non-volatile `DEFAULT` is instant (metadata-only). Changing a column type (`text` -> `varchar(N)` or widening `int4` -> `int8`) rewrites the table; widening `varchar(N)` -> `varchar(M)` or `text` is metadata-only.
- **Never rely on an unqualified `public` `search_path`:** Qualify schema names explicitly or pin `search_path` on roles/functions (`SET search_path = pg_catalog, app`).

## Quick Inspection & Verification SQL

```sql
-- 1. Inspect table constraints, validation status, and enforcement (PG 19)
SELECT conname, contype, convalidated, conenforced, pg_get_constraintdef(oid)
FROM pg_constraint
WHERE conrelid = 'app.orders'::regclass;

-- 2. Verify partition hierarchy and bounds
SELECT c.relname AS partition, pg_get_expr(c.relpartbound, c.oid) AS bound
FROM pg_inherits i
JOIN pg_class c ON c.oid = i.inhrelid
WHERE i.inhparent = 'app.events'::regclass
ORDER BY c.relname;
```

## References
- [Tables, Constraints, Identity & Generated Columns](./references/tables-constraints-and-generated-columns.md) — `IDENTITY` vs `serial`, `VIRTUAL` vs `STORED` generated columns, `NOT VALID` validation, `EXCLUDE` constraints, and PG 19 `ALTER CONSTRAINT [NOT] ENFORCED`.
- [Temporal Tables & Declarative Partitioning](./references/temporal-tables-and-partitioning.md) — Application-time `WITHOUT OVERLAPS` PK/UNIQUE, `PERIOD` foreign keys, `RANGE`/`LIST`/`HASH` partitioning, pruning, and `DETACH CONCURRENTLY`.
- [Online DDL, Views, Materialized Views & Schemas](./references/online-ddl-views-and-schemas.md) — Lock-safe `ALTER TABLE` matrix, zero-downtime migration recipes, views/materialized views, `search_path`, and `information_schema`.
