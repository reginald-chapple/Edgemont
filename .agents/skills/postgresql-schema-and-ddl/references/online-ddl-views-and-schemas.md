# Online DDL, Views, Materialized Views & Schemas

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5.8 Modifying Tables*, *Ch. 5.11 Schemas*, *Ch. 5.15–5.16*, *Ch. 35 Information Schema*, and *Part VI `ALTER TABLE` / `CREATE VIEW` / `CREATE MATERIALIZED VIEW`*).

## 1. Lock-Safe Online DDL Matrix

In PostgreSQL, `ALTER TABLE` often requests `ACCESS EXCLUSIVE`, which blocks all reads and writes—and more dangerously, **every new query queues behind a waiting `ACCESS EXCLUSIVE` lock**. Always wrap production DDL in a tight `lock_timeout`:

```sql
SET LOCAL lock_timeout = '2s';
ALTER TABLE orders ADD COLUMN shipped_at timestamptz;
```

| Operation | Table Rewrite? | Lock Acquired | Safe Production Pattern |
|---|---|---|---|
| `ADD COLUMN col type` (nullable) | No | `ACCESS EXCLUSIVE` (instant) | Use `lock_timeout` + retry |
| `ADD COLUMN col type DEFAULT const` (non-volatile) | No (PG 11+) | `ACCESS EXCLUSIVE` (instant) | Safe! Avoid volatile defaults like `gen_random_uuid()` on huge tables |
| `ADD COLUMN col type DEFAULT volatile_fn()` | **Yes** | `ACCESS EXCLUSIVE` (long!) | Add nullable -> backfill in batches -> `SET DEFAULT` -> `NOT NULL` |
| `DROP COLUMN col` | No (marks invisible) | `ACCESS EXCLUSIVE` (instant) | Instant, but space isn't reclaimed until tuples are rewritten (`REPACK`) |
| `SET NOT NULL` | Scans unless proven | `ACCESS EXCLUSIVE` (long!) | Add `CHECK (col IS NOT NULL) NOT VALID` -> `VALIDATE` -> `SET NOT NULL` (instant!) -> drop `CHECK` |
| `ALTER COLUMN ... TYPE text` (from `varchar(N)`) | No | `ACCESS EXCLUSIVE` (instant) | Instant metadata change |
| `ALTER COLUMN ... TYPE bigint` (from `integer`) | **Yes** | `ACCESS EXCLUSIVE` (long!) | Dual-write new column + trigger/app backfill + swap |
| `ADD CONSTRAINT ... CHECK/FK NOT VALID` | No | `SHARE ROW EXCLUSIVE` / `ACCESS EXCLUSIVE` (brief) | Follow with `VALIDATE CONSTRAINT` (`SHARE UPDATE EXCLUSIVE`) |
| `CREATE INDEX CONCURRENTLY` | No | `SHARE UPDATE EXCLUSIVE` | Never inside a transaction block; check `pg_index.indisvalid` afterward |

### Zero-Downtime `SET NOT NULL` Recipe
PostgreSQL uses an already-validated `CHECK (col IS NOT NULL)` constraint to skip the full-table scan during `SET NOT NULL`:

```sql
-- 1. Brief lock, no scan
ALTER TABLE users ADD CONSTRAINT chk_users_email_nn CHECK (email IS NOT NULL) NOT VALID;

-- 2. Full scan under SHARE UPDATE EXCLUSIVE (reads & writes continue)
ALTER TABLE users VALIDATE CONSTRAINT chk_users_email_nn;

-- 3. Instant metadata-only SET NOT NULL (uses validated CHECK constraint)
SET LOCAL lock_timeout = '2s';
ALTER TABLE users ALTER COLUMN email SET NOT NULL;

-- 4. Clean up redundant CHECK constraint
ALTER TABLE users DROP CONSTRAINT chk_users_email_nn;
```

## 2. Views & Materialized Views

### Regular Views
- **Simple views are automatically updatable** (`INSERT`/`UPDATE`/`DELETE`) when they select from a single relation without `DISTINCT`, `GROUP BY`, `HAVING`, `LIMIT`, `OFFSET`, set operations, or window functions.
- **`WITH (security_invoker = true)`:** By default, views check underlying table permissions as the **view owner**. Always set `security_invoker = true` when exposing views over tables protected by Row-Level Security (RLS) or least-privilege roles so caller privileges and RLS policies apply.
- **`WITH (security_barrier = true)`:** Prevents leaky user-supplied `WHERE` predicates (e.g., division-by-zero side channels) from being pushed down ahead of the view's security filter.
- **`WITH [LOCAL | CASCADED] CHECK OPTION`:** Rejects `INSERT`/`UPDATE` through an updatable view if the resulting row would no longer satisfy the view's `WHERE` clause.

### Materialized Views
```sql
CREATE MATERIALIZED VIEW mv_daily_revenue AS
SELECT date_trunc('day', created_at) AS day, sum(total_cents) AS revenue_cents
FROM orders
GROUP BY 1
WITH DATA;

-- Required for CONCURRENTLY refresh: unique index without WHERE clause
CREATE UNIQUE INDEX idx_mv_daily_revenue_day ON mv_daily_revenue (day);

-- Online refresh (readers see old snapshot until commit; never blocks SELECT)
REFRESH MATERIALIZED VIEW CONCURRENTLY mv_daily_revenue;
```
- `REFRESH MATERIALIZED VIEW` without `CONCURRENTLY` takes `ACCESS EXCLUSIVE`, blocking all readers.
- `REFRESH MATERIALIZED VIEW CONCURRENTLY` requires at least one `UNIQUE` index covering non-expression columns with no `WHERE` predicate.

## 3. Schemas, `search_path` & Dependency Tracking

- **Namespace isolation:** Organize tables by domain/module into dedicated schemas (`CREATE SCHEMA billing AUTHORIZATION billing_owner;`).
- **Harden `public` schema:** Since PG 15+, `CREATE` on `public` is revoked from `PUBLIC` by default. Never re-grant `CREATE ON SCHEMA public TO PUBLIC`.
- **`search_path` resolution:** Unqualified names resolve in `search_path` order, with `pg_catalog` implicitly searched first unless listed explicitly. For security-sensitive code, always schema-qualify object names or pin `SET search_path = pg_catalog, app;`.
- **Dependency tracking (`pg_depend`):** `DROP ... RESTRICT` (default) refuses to drop objects with dependents; `DROP ... CASCADE` recursively drops dependent views, foreign keys, indexes, and triggers—inspect dependents first before running `CASCADE`.

## 4. `information_schema` vs. `pg_catalog`

- **`information_schema` (Ch. 35):** SQL-standard, portable views (`tables`, `columns`, `table_constraints`, `key_column_usage`). Automatically filters objects by caller privileges; omits PostgreSQL-specific features (expression indexes, partial indexes, GiST/GIN opclasses, partitioning bounds, `EXCLUDE` constraints, generated column `VIRTUAL`/`STORED` distinctions).
- **`pg_catalog` (`pg_class`, `pg_attribute`, `pg_constraint`, `pg_index`, `pg_inherits`):** Faster and complete for PostgreSQL-native DDL introspection. Use `pg_get_constraintdef(oid)`, `pg_get_indexdef(oid)`, and `pg_get_expr(expr, relid)` for canonical SQL reconstruction.
