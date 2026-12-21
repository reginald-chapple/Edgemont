# Planner Statistics, Cost Calibration, Parallel Query & JIT

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 14.2–14.5*, *Ch. 15 Parallel Query*, *Ch. 30 JIT*, and *Ch. 69 How the Planner Uses Statistics*).

## 1. Planner Statistics & `CREATE STATISTICS`

PostgreSQL estimates selectivity from `pg_statistic` (readable via `pg_stats`), populated by `ANALYZE` / autovacuum:
- **`most_common_vals` (MCV) & `most_common_freqs`**
- **`histogram_bounds`** (for non-MCV values)
- **`n_distinct`** (negative values mean fraction of total rows, e.g., `-1.0` = unique)
- **`correlation`** (physical heap order vs. logical column order—critical for index scan cost!)

### Increasing Per-Column Resolution
For skewed high-cardinality columns where `default_statistics_target` (default `100`) misses important MCVs:
```sql
ALTER TABLE events ALTER COLUMN event_type SET STATISTICS 1000;
ANALYZE events;
```

### Extended Multivariate & Expression Statistics (`CREATE STATISTICS`)
By default, the planner assumes columns are independent: `WHERE country = 'US' AND state = 'CA'` multiplies `P(US) * P(CA)`, drastically underestimating rows! Fix with extended statistics:

```sql
-- Correlated columns: functional dependencies, joint distinct counts, and joint MCVs
CREATE STATISTICS stat_users_country_state (dependencies, ndistinct, mcv)
    ON country, state
    FROM users;

-- Expression statistics (e.g., JSONB extraction or date truncation used in WHERE/GROUP BY)
CREATE STATISTICS stat_orders_month_status
    ON (date_trunc('month', created_at)), status
    FROM orders;

ANALYZE users;
ANALYZE orders;
```
- `dependencies`: Improves multi-column equality `WHERE a = x AND b = y`.
- `ndistinct`: Improves `GROUP BY a, b` cardinality estimates.
- `mcv`: Captures exact joint frequencies for skewed combinations (supports `=`, `<`, `>`, `IS NULL`, `IN`, `OR`).

## 2. Core Planner Cost & Memory Parameters

| Parameter | Default | Practical Tuning Guidance |
|---|---|---|
| `random_page_cost` | `4.0` | Set to **`1.1`** on SSD/NVMe (`seq_page_cost = 1.0`) so index scans aren't artificially penalized |
| `effective_cache_size` | `4GB` | Set to **50–75% of total machine RAM** (hint only—allocates no memory; informs planner of OS + PG cache size) |
| `work_mem` | `4MB` | Per sort/hash **node** (not per connection!). Keep global modest (`16MB`–`64MB` for OLTP) and raise per-session (`SET LOCAL work_mem = '256MB'`) for heavy reports |
| `hash_mem_multiplier` | `2.0` | Multiplier on `work_mem` specifically for hash tables (Hash Join, Hash Aggregate, Memoize) |
| `effective_io_concurrency` | `16` | Number of concurrent I/O ops storage can sustain (often `16`–`200` on NVMe; PG 19 also auto-scales I/O workers!) |

## 3. Parallel Query (Ch. 15)

PostgreSQL parallelizes large sequential scans, index scans, bitmap heap scans, hash/merge/nested-loop joins, and aggregations under `Gather` / `Gather Merge` nodes.

- **Key GUCs:**
  - `max_worker_processes` (server-wide background worker ceiling)
  - `max_parallel_workers` (cluster-wide parallel query worker pool)
  - `max_parallel_workers_per_gather` (default `2`—increase to `4` for analytical workloads; set `0` to disable parallelism)
  - `min_parallel_table_scan_size` (`8MB`), `min_parallel_index_scan_size` (`512kB`)
- **What blocks parallelism:**
  1. Queries that write data (`INSERT`/`UPDATE`/`DELETE`/`MERGE`—though `CREATE TABLE AS`, `CREATE MATERIALIZED VIEW`, and `REFRESH MATERIALIZED VIEW` *can* parallelize their `SELECT`!).
  2. Calling any function marked **`PARALLEL UNSAFE`** (the default for user-defined functions!). Mark pure/read-only functions `PARALLEL SAFE` explicitly.
  3. Cursors (`DECLARE ... CURSOR`), `SERIALIZABLE` sub-cases, or functions marked `PARALLEL RESTRICTED` (can run only in the leader, never inside workers).

## 4. Just-In-Time (JIT) Compilation (Ch. 30)

LLVM JIT compiles tuple deforming and expression evaluation for expensive queries (`cost > jit_above_cost`, default `100000`).
- **When JIT helps:** Multi-million-row OLAP aggregations, wide-table projections, heavy arithmetic expressions.
- **When JIT hurts:** High-QPS OLTP queries with many partitions or complex expressions that barely cross `jit_above_cost`—LLVM compilation can take 20–100 ms for a query that executes in 2 ms!
- **Check in `EXPLAIN (ANALYZE)`:** Look at the `JIT:` footer (`Generation`, `Inlining`, `Optimization`, `Emission`). If JIT time is a large fraction of execution time, raise `jit_above_cost` (e.g., `500000`) or set `ALTER ROLE oltp_app SET jit = off;`.

## 5. Fast Bulk Loading (Ch. 14.4–14.5)
1. Use `COPY` (never single-row autocommit `INSERT`s).
2. Drop secondary indexes before initial load, then `CREATE INDEX` afterward (uses parallel B-tree builds + high `maintenance_work_mem`).
3. Defer foreign-key checks by adding FKs after load (or `ADD CONSTRAINT ... NOT VALID` + `VALIDATE`).
4. Temporarily raise `maintenance_work_mem` (e.g., `1GB`) and `max_wal_size` during bulk loads.
5. For disposable/recomputable staging tables, use `CREATE UNLOGGED TABLE` (skips WAL, vastly faster—automatically truncated after crash, never replicated to standbys).
