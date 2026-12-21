# PG 19 `pg_plan_advice`, `pg_stash_advice` & Workload Triage

Reference distilled from **PostgreSQL 19.0 Documentation** (*Appendix F.3 `auto_explain`*, *F.30 `pg_plan_advice`*, *F.31 `pg_prewarm`*, *F.33 `pg_stash_advice`*, and *F.34 `pg_stat_statements`*).

## 1. PG 19 `pg_plan_advice` (Controlling Planner Decisions)

`pg_plan_advice` lets you inspect, reproduce, and surgically override planner choices using a compact plan-advice mini-language—without editing application SQL.

### Step 1: Load & Capture Generated Advice
Add `pg_plan_advice` to `shared_preload_libraries` (or `session_preload_libraries`, or `LOAD 'pg_plan_advice';` in a session):

```sql
EXPLAIN (COSTS OFF, VERBOSE, PLAN_ADVICE)
SELECT * FROM orders o JOIN customers c ON o.customer_id = c.id
WHERE c.tier = 'enterprise';
-- Emits Query Identifier AND:
-- Generated Plan Advice:
--   JOIN_ORDER(c o)
--   HASH_JOIN(o)
--   INDEX_SCAN(c idx_customers_tier)
--   SEQ_SCAN(o)
--   NO_GATHER(c o)
```

### Step 2: Trim & Apply Advice Minimally
Only pin the specific decision that went wrong so the planner remains free to adapt everything else:
```sql
-- Test in a session before stashing globally
SET pg_plan_advice.advice = 'JOIN_ORDER(c o) NESTED_LOOP_PLAIN(o) INDEX_SCAN(o idx_orders_customer_id)';
EXPLAIN (ANALYZE, BUFFERS, PLAN_ADVICE) SELECT ...;
```

### Core Advice Tags
- **Scan methods:** `SEQ_SCAN(t)`, `INDEX_SCAN(t idx_name)`, `INDEX_ONLY_SCAN(t idx_name)`, `BITMAP_HEAP_SCAN(t)`, `TID_SCAN(t)`, `FOREIGN_JOIN(t1 t2)`, `DO_NOT_SCAN(t)`
- **Join order:** `JOIN_ORDER(a b c)` (outer-deep left-to-right), `JOIN_ORDER(a (b c) d)` (bushy/inner sublist), `JOIN_ORDER({a b} c)` (either order for `a, b`)
- **Join methods:** `HASH_JOIN(inner)`, `MERGE_JOIN_PLAIN(inner)`, `MERGE_JOIN_MATERIALIZE(inner)`, `NESTED_LOOP_PLAIN(inner)`, `NESTED_LOOP_MATERIALIZE(inner)`, `NESTED_LOOP_MEMOIZE(inner)`
- **Parallelism:** `GATHER(t)`, `GATHER_MERGE(t)`, `NO_GATHER(t)`

## 2. PG 19 `pg_stash_advice` (Automatic Application by `query_id`)

`pg_stash_advice` maps `query_id` -> plan advice strings in dynamic shared memory (with optional automatic disk persistence to `pg_stash_advice.tsv`) so advice applies automatically whenever a matching query is planned.

### Setup & Workflow
```ini
# postgresql.conf (requires restart)
shared_preload_libraries = 'pg_stat_statements, pg_plan_advice, pg_stash_advice'
compute_query_id = auto
pg_stash_advice.persist = on          # default: on (persists to pg_stash_advice.tsv)
pg_stash_advice.persist_interval = 30 # seconds
```

```sql
CREATE EXTENSION pg_stash_advice;

-- 1. Create a named stash and bind trimmed advice to the query_id from EXPLAIN (VERBOSE)
SELECT pg_create_advice_stash('prod_overrides');
SELECT pg_set_stashed_advice(
    'prod_overrides',
    -4829104829104821,
    'JOIN_ORDER(c o) INDEX_SCAN(o idx_orders_customer_id)'
);

-- 2. Activate per database, per role, or globally
ALTER DATABASE app SET pg_stash_advice.stash_name = 'prod_overrides';

-- 3. Inspect or remove entries (passing NULL removes the entry)
SELECT * FROM pg_get_advice_stashes();
SELECT * FROM pg_get_advice_stash_contents('prod_overrides');
SELECT pg_set_stashed_advice('prod_overrides', -4829104829104821, NULL);
```

### Important Caveats
- **Cached plans:** Stashed advice only takes effect when a query is **planned** (existing cached prepared-statement plans are unaffected until invalidated/re-prepared).
- **Performance cost:** Applying plan advice adds planning overhead even if the plan doesn't change—stash only queries with proven planner instability.
- **Security note:** Only superusers (or roles granted `EXECUTE`) can modify stashes, but **any user** can `SET pg_stash_advice.stash_name` in their session and observe stashed advice via `EXPLAIN`—do not embed sensitive info in advice strings.

## 3. Workload Triage: `pg_stat_statements`, `auto_explain` & `pg_prewarm`

### `pg_stat_statements` (Always Enable in Production)
Tracks normalized query execution stats across all sessions (`shared_preload_libraries = 'pg_stat_statements'`).
- Triage by **total impact** (`total_exec_time`), **tail latency** (`max_exec_time` / `stddev_exec_time`), **I/O** (`shared_blks_read`), and **disk spills** (`temp_blks_written`).
- Enable `pg_stat_statements.track_planning = on` briefly when diagnosing high planning time (e.g., huge partition counts).

### `auto_explain` (Log Slow Query Plans Automatically)
```ini
# postgresql.conf or per-role/session
session_preload_libraries = 'auto_explain'
auto_explain.log_min_duration = '500ms'
auto_explain.log_analyze = on
auto_explain.log_buffers = on
auto_explain.log_timing = off       # lowers overhead on high-QPS systems!
auto_explain.log_nested_statements = on
auto_explain.sample_rate = 0.1      # sample 10% to keep log volume bounded
```
- **Caution:** `auto_explain.log_analyze = on` with `log_timing = on` instruments every plan node with clock calls on *every* query, which can noticeably slow high-QPS OLTP workloads—set `log_timing = off` or `sample_rate < 1.0` in production!

### `pg_prewarm` (Cache Warmup After Restart/Failover)
Add `pg_prewarm` to `shared_preload_libraries` (`pg_prewarm.autoprewarm = on`, default) to automatically dump `shared_buffers` block lists periodically and reload them on restart, eliminating cold-cache latency spikes.
