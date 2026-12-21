# Reliability, Data Checksums, `amcheck` & Bloat Inspection

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 28 Reliability & WAL* and *Appendix F.1 `amcheck` / F.35 `pgstattuple` / F.38 `pg_visibility` / F.39 `pg_walinspect`*).

## 1. Data Checksums & Storage Reliability

- **Always enable data checksums** (`initdb --data-checksums`, or `pg_checksums --enable` offline) to detect silent storage/disk bit-rot immediately on page reads.
- Check status at runtime: `SHOW data_checksums;` and monitor `pg_stat_database.checksum_failures`.
- Pair with `pg_verifybackup` on base backups to validate backup manifests and page checksums before you ever need a restore.

## 2. Verifying Table & Index Integrity with `amcheck` (Appendix F.1)

```sql
CREATE EXTENSION IF NOT EXISTS amcheck;

-- 1. Verify B-tree index structure (SHARE lock; fast)
SELECT bt_index_check('app.idx_orders_pkey'::regclass, heapallindexed => true);

-- 2. Deeper parent/child + rootdescend verification (SHARE lock; thorough)
SELECT bt_index_parent_check('app.idx_orders_pkey'::regclass,
                             heapallindexed => true,
                             rootdescend => true);

-- 3. Verify heap table pages, TOAST pointers, and visibility (ACCESS SHARE lock!)
SELECT blkno, offnum, lp_off, msg
FROM verify_heapam('app.orders'::regclass,
                   on_error_stop => false,
                   check_toast => true,
                   skip => 'none')
LIMIT 50;
```
- **Best practice:** Run `amcheck` on a **restored backup or standby** (or during low-traffic windows) after OS/glibc upgrades, storage incidents, or kernel crashes to prove zero silent index/heap corruption.
- **Repairing index corruption:** If `bt_index_check` reports corruption on an index (and `verify_heapam` is clean), rebuild the index with `REINDEX INDEX CONCURRENTLY`.

## 3. Measuring True Bloat with `pgstattuple` & `pg_visibility`

Row-estimate bloat queries are approximate; `pgstattuple` measures exact physical dead/free space:

```sql
CREATE EXTENSION IF NOT EXISTS pgstattuple;

-- Fast approximate scan (uses Visibility Map — safe on large live tables!)
SELECT table_len, approx_tuple_percent, dead_tuple_percent, approx_free_percent
FROM pgstattuple_approx('app.orders');

-- Exact B-tree index leaf density (avg_leaf_density < 50% signals significant bloat)
SELECT index_size, avg_leaf_density, leaf_fragmentation
FROM pgstatindex('app.idx_orders_customer_id');
```

- **Visibility Map health (`pg_visibility`):** If Index-Only Scans show high `Heap Fetches`, inspect `pg_visibility_map_summary('app.orders')` (`all_visible` vs `all_frozen` vs total pages) to confirm whether `VACUUM` is keeping up.

## 4. Low-Level WAL Forensics (`pg_walinspect`)

When investigating unexpected WAL spikes (e.g., sudden gigabytes of WAL/hour from full-page images or bloated updates), inspect WAL record types directly from SQL:
```sql
CREATE EXTENSION IF NOT EXISTS pg_walinspect;

-- Summarize WAL volume by resource manager & record type over a recent LSN range
SELECT resource_manager, record_type, count,
       pg_size_pretty(combined_size) AS total_size,
       pg_size_pretty(fpi_size) AS fpi_bytes
FROM pg_get_wal_stats('0/10000000', '0/20000000')
ORDER BY combined_size DESC
LIMIT 15;
```
- If `fpi_size` dominates, increase `checkpoint_timeout` / `max_wal_size`, enable `wal_compression = zstd`, and check for random-key UUIDv4 B-tree page splits (switch to `uuidv7()`).
