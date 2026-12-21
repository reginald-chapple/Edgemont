# Logical Decoding, `pgoutput`, Replication Origins & CDC Consumers

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 47 Logical Decoding*, *Ch. 48 Replication Progress Tracking*, and *Appendix E.1 Release 19*).

## 1. Logical Decoding & Output Plugins

Logical decoding transforms the physical WAL stream into an ordered stream of logical row changes (`BEGIN`, `INSERT`, `UPDATE`, `DELETE`, `TRUNCATE`, `COMMIT`) via a replication slot and an **output plugin**:
- **`pgoutput` (built-in, recommended):** Standard binary protocol used by PostgreSQL's built-in logical replication and modern CDC connectors (e.g., Debezium). Zero third-party server extensions required, supports publications, row filters, column lists, and streaming transactions.
- **`test_decoding` (contrib):** Text-format debugging plugin for local inspection (`pg_logical_slot_peek_changes`)—never use in production.

## 2. Memory Spills, Streaming & Two-Phase Decoding

- **`logical_decoding_work_mem` (default `64MB`):** Reorder buffer limit per logical decoding session before in-progress transactions spill to disk (or stream early if `streaming` is enabled).
- **PG 19 `mem_exceeded_count`:** Inspect `pg_stat_replication_slots` for `mem_exceeded_count`, `spill_txns`, `spill_bytes`, `stream_txns`, and `stream_bytes`:
  ```sql
  SELECT slot_name, spill_txns, pg_size_pretty(spill_bytes) AS spilled,
         stream_txns, mem_exceeded_count
  FROM pg_stat_replication_slots;
  ```
- **Large transactions:** Enable `streaming = parallel` on subscriptions so large transactions apply concurrently in parallel workers instead of waiting for `COMMIT` and spilling to disk.
- **Two-phase commit (`two_phase = true`):** Decodes `PREPARE TRANSACTION` immediately rather than waiting for `COMMIT PREPARED`.

## 3. Replication Origins & Progress Tracking (Ch. 48)

Replication origins (`pg_replication_origin_create`, `pg_replication_origin_session_setup`, `pg_replication_origin_advance`) record the exact remote LSN applied by a subscriber or custom CDC consumer inside WAL, ensuring **crash-safe, exactly-once replay** and preventing infinite loops in bidirectional/multi-node topologies (`origin = none`).
- **PG 19 parallel SQL replication:** `pg_replication_origin_session_setup(node_name, pid)` now accepts an optional **`pid`** parameter so multiple parallel worker sessions can coordinate progress on the same replication origin safely.

## 4. CDC Operational Guardrails

1. **Always set `max_slot_wal_keep_size` and `idle_replication_slot_timeout`:** A dead CDC connector will otherwise retain WAL indefinitely and crash the primary with `ENOSPC`.
2. **Send periodic heartbeats on low-traffic databases:** If a database has zero writes to published tables while *other* databases on the same cluster generate heavy WAL, the CDC slot's `confirmed_flush_lsn` won't advance—holding WAL until a heartbeat table update advances the slot!
3. **Avoid long-running transactions on the publisher:** Long open write transactions pin `catalog_xmin`, blocking `VACUUM` on system catalogs and bloating `pg_class`/`pg_attribute`.
