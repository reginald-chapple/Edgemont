# Multicolumn, Partial, Covering, Expression Indexes & Online Maintenance

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 11.3–11.12* and *Part VI `CREATE INDEX` / `REINDEX`*).

## 1. Multicolumn B-tree Key Ordering

A multicolumn B-tree on `(a, b, c)` is ordered lexicographically by `a`, then `b`, then `c`.
- **Golden rule:** Put **equality (`=`) columns first**, then **range (`<`, `>`, `BETWEEN`) or `ORDER BY` columns last**.
  ```sql
  -- Supports: WHERE account_id = $1 AND status = $2 AND created_at >= $3 ORDER BY created_at DESC
  CREATE INDEX idx_orders_acct_status_created
      ON orders (account_id, status, created_at DESC);
  ```
- **Leading-column rule:** `(a, b, c)` efficiently serves queries on `(a)`, `(a, b)`, and `(a, b, c)`. Queries filtering only on `(b)` or `(c)` rarely benefit (except via B-tree skip scan when `a` has very few distinct values).
- **Mixed sort directions & `NULLS`:** An index on `(a ASC, b DESC)` can be scanned forward for `ORDER BY a ASC, b DESC` and backward for `ORDER BY a DESC, b ASC`, but **cannot** avoid a sort for `ORDER BY a ASC, b ASC`! Match `NULLS FIRST` / `NULLS LAST` explicitly when sorting nullable columns.
- **Avoid over-indexing:** Every extra index slows `INSERT`/`DELETE`, disables HOT updates on indexed columns, increases WAL volume, and consumes `shared_buffers`. Keep indexes lean and purposeful.

## 2. Covering Indexes (`INCLUDE`) & Index-Only Scans

```sql
-- Unique key is (email), while (id, status) are stored only in leaf pages for Index-Only Scans
CREATE UNIQUE INDEX idx_users_email_cov
    ON users (email) INCLUDE (id, status);
```
- **Why `INCLUDE` beats adding columns to the key:** Payload columns are stored only in B-tree leaf pages (keeping internal branch pages compact and preserving `UNIQUE` semantics on the key alone), and `INCLUDE` columns don't even need a B-tree operator class (e.g., `INCLUDE (metadata)` on `jsonb`!).
- **Visibility Map requirement:** An Index-Only Scan still fetches heap pages (`Heap Fetches: N` in `EXPLAIN (ANALYZE)`) for any page not marked `all-visible` in the table's Visibility Map. If `Heap Fetches` is high, tune per-table autovacuum (`autovacuum_vacuum_insert_scale_factor` / `autovacuum_vacuum_scale_factor`) so `VACUUM` marks pages all-visible promptly.

## 3. Partial & Expression Indexes

### Partial Indexes (`WHERE ...`)
```sql
-- Only index active/unprocessed rows (often < 1% of table size!)
CREATE INDEX idx_jobs_pending
    ON jobs (run_at, id)
    WHERE status = 'pending';

-- Enforce uniqueness only among non-deleted records
CREATE UNIQUE INDEX idx_users_active_email
    ON users (lower(email))
    WHERE deleted_at IS NULL;
```
- **Planner requirement:** The query's `WHERE` clause must logically imply the index's `WHERE` predicate (`WHERE status = 'pending' AND run_at <= now()`). Parameterized predicates like `WHERE status = $1` will **not** match `WHERE status = 'pending'`!

### Expression Indexes
```sql
CREATE INDEX idx_users_lower_email ON users (lower(email));
```
- Expression functions must be strictly `IMMUTABLE`.
- Queries must write the **exact matching expression** (`WHERE lower(email) = lower($1)`).
- PostgreSQL automatically gathers per-expression statistics on expression indexes during `ANALYZE`—run `ANALYZE table_name;` immediately after creating an expression index so the planner sees accurate row estimates.

## 4. Collations & Prefix `LIKE` (`*_pattern_ops`)

- In databases with a non-`C` locale (e.g., `en_US.UTF-8` or ICU), a standard B-tree index on `text` **cannot** accelerate `LIKE 'prefix%'` because locale collation rules differ from byte-wise prefix ordering.
- **Fix:** Either use `COLLATE "C"` or specify `text_pattern_ops` / `varchar_pattern_ops`:
  ```sql
  CREATE INDEX idx_products_sku_prefix ON products (sku text_pattern_ops);
  -- Now accelerates: WHERE sku LIKE 'ABC-%'
  ```
- Note: A `text_pattern_ops` index supports `=` and prefix `LIKE`, but **not** locale-sensitive `<`/`>`/`ORDER BY`.

## 5. Online Index Lifecycle (`CONCURRENTLY`)

```sql
-- Build without blocking reads or writes (MUST run outside BEGIN/COMMIT)
CREATE INDEX CONCURRENTLY idx_orders_customer_id ON orders (customer_id);

-- Rebuild bloated or corrupted index online
REINDEX INDEX CONCURRENTLY idx_orders_customer_id;

-- Drop without blocking reads/writes
DROP INDEX CONCURRENTLY IF EXISTS idx_orders_legacy;
```
- **Two-phase scan:** `CREATE INDEX CONCURRENTLY` performs two table scans and waits for older transactions to finish; it takes longer and uses more I/O than a blocking build, and cannot run inside a transaction block.
- **Always check `indisvalid`:** If `CREATE INDEX CONCURRENTLY` fails (e.g., unique violation or cancellation), it leaves behind an **`INVALID`** index (`pg_index.indisvalid = false`) that the planner ignores but every `INSERT`/`UPDATE` still maintains! Drop it with `DROP INDEX CONCURRENTLY` (or rebuild with `REINDEX INDEX CONCURRENTLY`).
- **Foreign key reminder:** PostgreSQL **never** automatically creates indexes on referencing (child) foreign-key columns—always index child FK columns manually unless the parent is never deleted/updated and you never join parent -> child.
