# Reading `EXPLAIN (ANALYZE, BUFFERS, IO, WAL)` & `pg_overexplain`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 14.1 Using EXPLAIN*, *Appendix E.1.3.3.3 EXPLAIN*, and *Appendix F.29 `pg_overexplain`*).

## 1. Recommended `EXPLAIN` Invocation

```sql
EXPLAIN (ANALYZE, BUFFERS, IO, WAL, SETTINGS, VERBOSE)
SELECT ...;
```

| Option | What It Reveals |
|---|---|
| `ANALYZE` | Actually executes the query and reports `actual time`, `actual rows`, and `loops` |
| `BUFFERS` | `shared hit` (RAM cache), `shared read` (disk/OS read), `shared dirtied`/`written`, `temp read/written` (disk spill!) |
| `IO` *(PG 19)* | Asynchronous I/O activity per plan node (AIO batching & wait behavior) |
| `WAL` *(PG 19)* | WAL records, full-page images (`fpi`), **full-page write bytes (new in PG 19)**, and total WAL bytes |
| `SETTINGS` | Non-default planner/work_mem/cost GUCs active in the session |
| `VERBOSE` | Output column lists, schema-qualified relation names, and **`Query Identifier`** (needed for `pg_stash_advice`) |
| `MEMORY` | Planner memory usage during planning |

## 2. How to Read Execution Numbers

- **`actual time=first_row..all_rows rows=N loops=L`:**
  - Reported time and `rows` are **averages per loop**, NOT totals! Total time for a node = `all_rows × loops`; total rows produced = `rows × loops`.
  - Execution time is **cumulative** (includes child nodes). Subtract child time from parent time to find where CPU/I/O is actually spent.
- **Red flags to look for immediately:**
  1. **Large estimation error** (`rows=1` estimated vs `actual rows=100000` -> stale `ANALYZE`, correlated columns needing `CREATE STATISTICS`, or non-sargable predicate).
  2. **`Rows Removed by Filter: 500000`** on an Index Scan or Seq Scan -> missing or poorly ordered index; index returns too many candidates that must be filtered in the heap.
  3. **`Sort Method: external merge Disk: ...kB`** or **`Batches: 8` on Hash** -> `work_mem` is too small for the sort/hash, spilling to temporary files (`temp written`).
  4. **`Heap Fetches: N` (high) on Index Only Scan** -> Visibility Map is stale; table needs more aggressive `VACUUM`.
  5. **`Loops: 50000` under a Nested Loop with Seq Scan or deep Index Scan** -> Planner underestimated outer side; Hash Join or Merge Join would be vastly faster.

## 3. Scan, Join & Caching Nodes

### Scan Nodes
- **`Seq Scan`:** Full table scan—optimal when reading a large fraction of the table (>10–20%) or tiny tables.
- **`Index Scan`:** Traverses index + fetches heap tuples in index order. Great for high selectivity or `ORDER BY ... LIMIT`.
- **`Index Only Scan`:** Reads only the index when all needed columns are in the index (or `INCLUDE`) and pages are all-visible.
- **`Bitmap Index Scan` + `Bitmap Heap Scan`:** Collects matching TIDs into a bitmap, then reads heap pages sequentially (avoiding random I/O). Watch for **`Heap Blocks: lossy=...`** (means `work_mem` overflowed the TID bitmap, forcing page-level rechecks!).

### Join Nodes
- **`Nested Loop`:** For each outer row, probes inner side (ideally via an index). Fast for small outer sets or `LIMIT` queries; catastrophic if outer row count is underestimated.
- **`Hash Join`:** Builds an in-memory hash table on the smaller (inner) input, probes with outer input. Fast for large unsorted equi-joins; spills to disk if hash table exceeds `work_mem * hash_mem_multiplier`.
- **`Merge Join`:** Joins two inputs already sorted on the join key (via B-tree index or explicit `Sort`). Streams efficiently with low memory.

### `Memoize` Node (Enhanced in PG 19)
Caches results of parameterized inner probes (e.g., repeated foreign-key lookups inside a `Nested Loop`).
- **PG 19 enhancement:** `EXPLAIN` now shows **estimated cache hits and lookup counts** on `Memoize` nodes, letting you see why the planner expected Memoize to win (or why it avoided it).

## 4. Deep Diagnostics with `pg_overexplain` (Appendix F.29)

Load `pg_overexplain` (`LOAD 'pg_overexplain';` or `session_preload_libraries`) for internal planner debugging:
- **`EXPLAIN (DEBUG)`:** Displays internal plan-node fields (per-node `disabled_nodes`, parallel/initplan flags, targetlist details, RTIs).
- **`EXPLAIN (RANGE_TABLE)`:** Dumps the planner's Range Table entries (aliases, RTE kinds, lock modes, permission-check info)—especially helpful when diagnosing why a view, CTE, or partitioned join planned unexpectedly.
