---
name: postgresql-monitoring-and-troubleshooting
description: >-
  Guides PostgreSQL 19 live observability, lock/wait-event diagnostics, I/O and
  WAL telemetry, logging, and SQLSTATE error triage: pg_stat_activity &
  pg_blocking_pids(), PG 19 wait event renames (BUFFER/BufferCleanup,
  BufferShared/BufferShareExclusive/BufferExclusive), pg_stat_io, pg_stat_wal
  FPI bytes, pg_stat_checkpointer, pg_stat_progress_repack/vacuum/basebackup,
  PG 19 log_lock_waits default on, per-process log_min_messages (type:level),
  pg_get_multixact_stats(), and Appendix A SQLSTATE retry vs fatal mapping.
  Use when diagnosing live production incidents, locks, waits, or SQL errors.
---

# PostgreSQL 19 Monitoring, Diagnostics & Troubleshooting

Authoritative observability, incident-triage, and error-code guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 27 Monitoring Database Activity*, *Ch. 52–53 System Catalogs & Views*, *Appendix A SQLSTATE Error Codes*, and *Appendix E.1 Release 19*).

> **Scope Distinction:** Use **`postgresql-monitoring-and-troubleshooting`** for live session/lock/wait-event triage, `pg_stat_*` views, progress views, structured logging, and `SQLSTATE` classification. Use **`postgresql-query-planning-and-performance`** for `EXPLAIN` and `pg_stat_statements`/`auto_explain` query tuning; **`postgresql-server-configuration-and-maintenance`** for autovacuum/WAL/checkpoint/REPACK remediation; and **`postgresql-concurrency-and-mvcc`** for fixing locking and isolation bugs.

## High-Priority Monitoring & Incident Triage Rules

### 1. Triage Live Incidents in Order: Blocking -> Wait Events -> Long Transactions (Ch. 27.2)
- **Find the root blocker first, never guess:** Use `pg_blocking_pids(pid)` on `pg_stat_activity` to identify the exact head-of-line session blocking everyone else (often an `idle in transaction` session holding a lock or an `ALTER TABLE` waiting on `ACCESS EXCLUSIVE`!).
- **Inspect `wait_event_type` + `wait_event`:** Tells you immediately whether a slow backend is CPU-bound (`wait_event IS NULL`), blocked on a `Lock`, waiting on `IO`, contending on `LWLock`, or waiting on `ClientRead`.
- **Update PG 19 wait-event dashboards/alerts:** PostgreSQL 19 renamed `BUFFERPIN` -> **`BUFFER`** (`BufferPin` -> **`BufferCleanup`**) and replaced `BufferContent` with **`BufferShared`**, **`BufferShareExclusive`**, and **`BufferExclusive`** (plus added `COPY` I/O and WAL write/flush LSN wait events).
- **Prefer `pg_cancel_backend(pid)` before `pg_terminate_backend(pid)`:** `cancel` aborts only the active query; `terminate` kills the entire backend connection.

### 2. Track I/O, WAL, Checkpoints, Multixacts & Progress Views (Ch. 27.2–27.4)
- **Use `pg_stat_io` for cluster-wide I/O bottlenecks:** Breaks down `reads`, `writes`, `extends`, `hits`, `evictions`, and `fsyncs` by backend type and object (`relation`, `temp relation`, `wal`).
- **Watch WAL full-page image bloat (PG 19):** `pg_stat_wal` and `pg_stat_get_backend_wal()` now report **WAL full-page write bytes**, and `pg_stat_checkpointer` separates `num_timed` vs `num_requested` checkpoints.
- **Monitor long operations via `pg_stat_progress_*`:** `pg_stat_progress_vacuum`, `pg_stat_progress_repack` (new in PG 19), `pg_stat_progress_create_index`, `pg_stat_progress_analyze`, `pg_stat_progress_copy`, and `pg_stat_progress_basebackup` (PG 19 adds `backup_type`: `full`|`incremental`).
- **PG 19 multixact & reset visibility:** Use `pg_get_multixact_stats()` to track multixact pressure, and `stats_reset` (added in PG 19 to `pg_stat_all_tables`, `pg_stat_all_indexes`, `pg_stat_user_functions`, `pg_stat_database_conflicts`) to know how long counters have accumulated.

### 3. Production Logging & `SQLSTATE` Classification (Ch. 19.8, Appendix A)
- **PG 19 enables `log_lock_waits = on` by default** and supports per-process `log_min_messages` (`type:level`, e.g., `autovacuum:debug1, all:warning`) plus `log_autoanalyze_min_duration`.
- **Classify `SQLSTATE` codes cleanly in application code:**
  - **Retryable transaction conflicts:** `40001` (`serialization_failure`), `40P01` (`deadlock_detected`), `55P03` (`lock_not_available` if desired).
  - **Constraint / domain errors (never blindly retry):** `23505` (`unique_violation`), `23503` (`foreign_key_violation`), `23514` (`check_violation`), `23P01` (`exclusion_violation`).
  - **Transient infra/connection errors (reconnect + idempotent retry):** Class `08*` (connection), `57P01`/`57P02`/`57P03` (admin shutdown / crash / recovery), `53300` (`too_many_connections`).

## Quick Incident Triage SQL

```sql
-- 1. Active sessions, wait events, and who is blocking whom
SELECT pid, usename, state, wait_event_type, wait_event,
       now() - xact_start AS xact_age,
       pg_blocking_pids(pid) AS blocked_by,
       left(query, 100) AS query
FROM pg_stat_activity
WHERE state <> 'idle'
ORDER BY xact_age DESC NULLS LAST;

-- 2. Snapshot of I/O misses & evictions by backend type
SELECT backend_type, object, context, reads, hits, writes, evictions
FROM pg_stat_io
WHERE reads > 0 OR writes > 0 OR evictions > 0
ORDER BY reads DESC;
```

## References
- [Live Activity, Lock Trees & PG 19 Wait Events](./references/activity-locks-and-wait-events.md) — `pg_stat_activity`, recursive blocker tree SQL, `pg_locks`/`pgrowlocks`, PG 19 wait-event renames, and safe session cancellation.
- [System Telemetry: `pg_stat_io`, `pg_stat_wal`, Progress Views & Multixacts](./references/system-stats-io-wal-and-progress.md) — Interpreting `pg_stat_io`, PG 19 WAL FPI bytes, `pg_stat_checkpointer`, `pg_stat_progress_*`, `pg_get_multixact_stats()`, and `pg_dsm_registry_allocations`.
- [Structured Logging, Catalog Introspection & `SQLSTATE` Error Triage](./references/logging-catalogs-and-sqlstate.md) — PG 19 per-process `log_min_messages`, `log_lock_waits`, essential `pg_catalog` queries, and Appendix A `SQLSTATE` retry vs. fatal classification.
