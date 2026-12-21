# Autovacuum, XID Wraparound & PG 19 `REPACK (CONCURRENTLY)`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 24 Routine Maintenance*, *Part VI `REPACK`*, and *Appendix E.1 Release 19*).

## 1. Autovacuum Mechanics & Per-Table Tuning

Autovacuum triggers on a table when:
- **Dead tuples** >= `autovacuum_vacuum_threshold` (`50`) + `autovacuum_vacuum_scale_factor` (`0.2`) × `reltuples`
- **Inserted tuples** >= `autovacuum_vacuum_insert_threshold` (`1000`) + `autovacuum_vacuum_insert_scale_factor` (`0.2`) × `reltuples` (critical for marking pages all-visible for Index-Only Scans!)
- **Modified tuples** >= `autovacuum_analyze_threshold` (`50`) + `autovacuum_analyze_scale_factor` (`0.1`) × `reltuples`

### Per-Table Overrides for Large Hot Tables
```sql
ALTER TABLE app.orders SET (
    autovacuum_vacuum_scale_factor = 0.02,
    autovacuum_analyze_scale_factor = 0.01,
    autovacuum_vacuum_cost_limit = 1000,
    fillfactor = 85  -- leaves headroom for HOT updates!
);
```

### PostgreSQL 19 Autovacuum Enhancements
1. **Parallel index autovacuum & shared cost budget:** Autovacuum can now vacuum multiple indexes of a large table in parallel, and parallel vacuum leaders + workers **share** the `vacuum_cost_limit` budget (preventing parallel workers from exceeding configured I/O limits).
2. **Urgency prioritization scoring:** Instead of processing tables in fixed catalog order, PG 19 prioritizes tables using configurable score weights:
   - `autovacuum_freeze_score_weight`
   - `autovacuum_multixact_freeze_score_weight`
   - `autovacuum_vacuum_score_weight`
   - `autovacuum_vacuum_insert_score_weight`
   - `autovacuum_analyze_score_weight`
3. **Dedicated auto-analyze logging:** PG 19 adds `log_autoanalyze_min_duration` (separating analyze logs from `log_autovacuum_min_duration`), and adds memory usage, parallelism, and WAL full-page write bytes to `VACUUM (VERBOSE)` and autovacuum logs.

## 2. Transaction ID (XID) & Multixact Wraparound Prevention (Ch. 24.1.5)

PostgreSQL's 32-bit XIDs wrap around every ~2 billion transactions. `VACUUM` freezes old tuples (`relfrozenxid`) before wraparound.
- **PG 19 early warning:** PostgreSQL 19 warns clients and logs when wraparound is **< 100 million** XIDs/multixacts away (raised from 40M).
- **What blocks `VACUUM` from reclaiming dead tuples / advancing horizons (the 4 culprits):**
  1. Long-running **idle-in-transaction** or open transactions (`pg_stat_activity` — mitigate with `idle_in_transaction_session_timeout` and `transaction_timeout`).
  2. Abandoned **replication slots** (`pg_replication_slots` where `active = false` — mitigate with `max_slot_wal_keep_size` and `idle_replication_slot_timeout`).
  3. Orphaned **prepared transactions** (`pg_prepared_xacts`).
  4. Long queries on a standby with `hot_standby_feedback = on`.
- **Wraparound emergency:** When `age(relfrozenxid)` crosses `vacuum_failsafe_age` (default `1.6B`), `VACUUM` automatically enters failsafe mode (disabling cost delays and skipping index cleanup) to freeze pages as fast as possible. You can also run `VACUUM (FREEZE, INDEX_CLEANUP OFF, TRUNCATE OFF) tbl;` manually.

## 3. Online Table Compaction: PG 19 `REPACK (CONCURRENTLY)`

`VACUUM` frees dead space for reuse inside the table file but rarely shrinks the OS file size. **PostgreSQL 19** introduces `REPACK` (replacing `VACUUM FULL` and `CLUSTER`, which remain as compatibility aliases):

```sql
-- Online bloat removal without blocking reads/writes (replaces pg_repack extension!)
REPACK (CONCURRENTLY, VERBOSE, ANALYZE) app.orders;

-- Online bloat removal + physical clustering by an index
REPACK (CONCURRENTLY, VERBOSE) app.orders USING INDEX idx_orders_customer_created;

-- Monitor live progress
SELECT pid, relid::regclass, phase, heap_blks_total, heap_blks_scanned, tuples_done
FROM pg_stat_progress_repack;
```

### Critical `REPACK` Rules
- **Blocking vs. Concurrent:** Without `CONCURRENTLY`, `REPACK` holds `ACCESS EXCLUSIVE` for the entire rewrite (blocking all `SELECT`/DML!). Always pass `CONCURRENTLY` on live production tables.
- **Prerequisites:** Caller needs `MAINTAIN` privilege (`pg_maintain`); table must have **no `INVALID` indexes**; requires temporary disk space roughly equal to the table + all its indexes; concurrent mode uses logical decoding slots (configured via `max_repack_replication_slots`).
- **Transaction restrictions:** `REPACK (CONCURRENTLY)`, `REPACK (ANALYZE)`, database-wide `REPACK`, and partitioned-table `REPACK` cannot run inside an explicit transaction block.
- **Do NOT use `REPACK` for wraparound emergencies:** It rewrites the entire table + all indexes and can fail near completion on busy tables—use `VACUUM (FREEZE)` for wraparound!
