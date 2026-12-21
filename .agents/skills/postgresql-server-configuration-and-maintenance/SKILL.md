---
name: postgresql-server-configuration-and-maintenance
description: >-
  Guides PostgreSQL 19 server configuration, WAL/checkpoint/AIO tuning,
  autovacuum, XID wraparound prevention, online table compaction, and data
  integrity checks: shared_buffers/work_mem/max_wal_size, PG 19 automatic I/O
  worker scaling, PG 19 CHECKPOINT options, PG 19 parallel index autovacuum &
  prioritization score weights, 100M wraparound warnings, PG 19 REPACK
  (CONCURRENTLY) replacing VACUUM FULL/CLUSTER, pg_hosts.conf SNI, and
  amcheck/pgstattuple/pg_visibility corruption & bloat verification. Use when
  tuning postgresql.conf, managing autovacuum/bloat, or checking corruption.
---

# PostgreSQL 19 Server Configuration, Autovacuum & Maintenance

Authoritative server-tuning, WAL/checkpoint, autovacuum, online compaction, and integrity guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 18 Server Setup & Operation*, *Ch. 19 Server Configuration*, *Ch. 24 Routine Maintenance*, *Ch. 28 Reliability & WAL*, *Part VI `REPACK`/`CHECKPOINT`*, and *Appendix F `amcheck`/`pgstattuple`/`pg_visibility`/`pg_walinspect`*).

> **Scope Distinction:** Use **`postgresql-server-configuration-and-maintenance`** for `postgresql.conf`, memory/WAL/checkpoint/AIO tuning, autovacuum, XID wraparound, PG 19 `REPACK (CONCURRENTLY)`, and `amcheck`. Use **`postgresql-query-planning-and-performance`** for query-level `EXPLAIN` and planner cost GUCs; **`postgresql-backup-recovery-and-ha`** for backups/PITR/streaming HA; **`postgresql-monitoring-and-troubleshooting`** for `pg_stat_*` views and `log_min_messages`; and **`postgresql-security-and-auth`** for `pg_hba.conf` and TLS auth.

## High-Priority Server & Maintenance Rules

### 1. Memory, WAL, Checkpoints & PG 19 AIO / SNI (Ch. 19, Ch. 28)
- **Start with proven memory baselines:** `shared_buffers = 25% of RAM` (up to ~32–64 GB on Linux with huge pages), `effective_cache_size = 50–75% of RAM`, `maintenance_work_mem = 512MB–2GB`, and modest global `work_mem` (`16MB–64MB`) so high connection counts never OOM.
- **Smooth checkpoint I/O:** Size `max_wal_size` generously (e.g., `4GB–16GB+` on write-heavy systems), set `checkpoint_timeout = 15min–30min`, and keep `checkpoint_completion_target = 0.9` so dirty buffers flush steadily instead of causing latency cliffs. Never turn off `fsync` or `full_page_writes` in production!
- **PG 19 server highlights:**
  - **Automatic I/O worker scaling:** PG 19 dynamically scales async I/O worker processes based on workload demand.
  - **`CHECKPOINT (MODE 'fast'|'spread', FLUSH_UNLOGGED true|false)`:** Explicit options for manual checkpoints.
  - **Server-side SNI (`PGDATA/pg_hosts.conf`):** Host multiple TLS certificates/keys per hostname on a single PostgreSQL instance.

### 2. Autovacuum, Wraparound & PG 19 Scoring / Parallelism (Ch. 24)
- **Never disable autovacuum globally:** Dead tuples bloat tables/indexes, stall Index-Only Scans (stale Visibility Map), and risk catastrophic XID/multixact wraparound shutdown.
- **Tune per-table thresholds for large hot tables:** Default `autovacuum_vacuum_scale_factor = 0.2` waits until 20% of a 100M-row table is dead (20M dead tuples!). Lower `autovacuum_vacuum_scale_factor = 0.01`–`0.05` (or set a fixed `autovacuum_vacuum_threshold`) on hot tables.
- **PG 19 autovacuum upgrades:**
  - **Parallel index autovacuum** accelerates large-table index cleanup, and parallel vacuum leaders/workers now **share** `vacuum_cost_limit` (avoiding unintentional I/O bursts).
  - **Prioritization scoring weights** (`autovacuum_freeze_score_weight`, `autovacuum_multixact_freeze_score_weight`, `autovacuum_vacuum_score_weight`, `autovacuum_vacuum_insert_score_weight`, `autovacuum_analyze_score_weight`) order tables by urgency instead of catalog order.
  - **Separate logging GUCs:** `log_autoanalyze_min_duration` logs slow auto-analyzes independently of `log_autovacuum_min_duration`.
  - **Earlier wraparound warnings:** PG 19 warns clients and server logs when XID or multixact wraparound is **< 100 million** away (previously 40M).

### 3. Online Table Compaction with PG 19 `REPACK (CONCURRENTLY)` (Part VI `REPACK`)
- **Use `REPACK (CONCURRENTLY) tbl` instead of `VACUUM FULL` / `CLUSTER`:** PG 19 unifies `VACUUM FULL` and `CLUSTER` into `REPACK`, and adds `CONCURRENTLY` to reclaim disk space (and optionally cluster via `USING INDEX idx`) **without** holding `ACCESS EXCLUSIVE` for the full rewrite!
- **Operational constraints of `REPACK`:** Requires `MAINTAIN` privilege (e.g., `pg_maintain`), refuses tables with `INVALID` indexes, tracks progress in `pg_stat_progress_repack`, uses `max_repack_replication_slots` for concurrent mode, and is **not** a substitute for `VACUUM` during wraparound emergencies.

## Quick Maintenance & Health SQL

```sql
-- 1. Check XID wraparound age across databases (alert well before 1.5B; PG 19 warns at <100M left)
SELECT datname, age(datfrozenxid) AS xid_age, mxid_age(datminmxid) AS mxid_age
FROM pg_database
ORDER BY xid_age DESC;

-- 2. Online bloat reclamation in PG 19 + live progress monitoring
REPACK (CONCURRENTLY, VERBOSE, ANALYZE) app.orders;
SELECT * FROM pg_stat_progress_repack;
```

## References
- [Memory, WAL, Checkpoints, AIO & `postgresql.conf` Tuning](./references/memory-wal-checkpoints-and-aio.md) — `shared_buffers`/`work_mem`/huge pages, `max_wal_size`/`checkpoint_completion_target`, PG 19 AIO & `CHECKPOINT` options, `pg_hosts.conf` SNI, and `ALTER SYSTEM`.
- [Autovacuum, XID Wraparound & PG 19 `REPACK (CONCURRENTLY)`](./references/autovacuum-wraparound-and-repack.md) — Per-table autovacuum tuning, PG 19 parallel autovacuum & score weights, wraparound emergency recovery, and `REPACK (CONCURRENTLY)` usage/caveats.
- [Reliability, Data Checksums, `amcheck` & Bloat Inspection](./references/reliability-checksums-and-corruption.md) — `fsync`/`synchronous_commit`/`full_page_writes`, data checksums, `amcheck` verification, `pgstattuple`, `pg_visibility`, and `pg_walinspect`.
