---
name: postgresql-backup-recovery-and-ha
description: >-
  Guides PostgreSQL 19 backup, Point-in-Time Recovery (PITR), physical
  streaming replication, and high availability: pg_dump/pg_restore (-Fc/-Fd -j),
  PG 19 non-superuser pg_dump via pg_read_all_data (including large objects),
  pg_basebackup + incremental backups (summarize_wal, pg_combinebackup,
  pg_verifybackup), WAL archiving & archive modules (Ch. 49), PITR recovery
  targets, streaming/synchronous/cascading replication, replication slots &
  pg_rewind, and PG 19 WAIT FOR LSN standby consistency. Use when designing
  backups, PITR, or HA replication topologies.
---

# PostgreSQL 19 Backup, PITR & High Availability

Authoritative backup, disaster-recovery, PITR, and physical-replication guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 25 Backup & Restore*, *Ch. 26 HA, Load Balancing & Replication*, *Ch. 49 Archive Modules*, *Ch. 70 Backup Manifest Format*, and *Part VI Client/Server Applications*).

> **Scope Distinction:** Use **`postgresql-backup-recovery-and-ha`** for logical dumps, physical/incremental base backups, WAL archiving, PITR, physical streaming replication, failover, and `pg_rewind`. Use **`postgresql-logical-replication-and-cdc`** for table/sequence-level publications & subscriptions; **`postgresql-concurrency-and-mvcc`** for application-level `WAIT FOR LSN` semantics; **`postgresql-server-configuration-and-maintenance`** for WAL/checkpoint sizing; and **`postgresql-19-migration-and-whats-new`** for major-version `pg_upgrade` workflows.

## High-Priority Backup, PITR & HA Rules

### 1. Logical vs. Physical & Incremental Backups (Ch. 25, Ch. 70)
- **Choose the right backup tier:**
  - **Logical (`pg_dump -Fd -j 4` / `-Fc` + `pg_dumpall --globals-only`):** Best for selective schema/table restores, cross-version migrations, and small-to-medium databases. **PG 19 note:** `pg_read_all_data` now grants read access to large objects too, allowing clean non-superuser `pg_dump` runs!
  - **Physical (`pg_basebackup` + WAL archiving):** Required for large databases, fast full-cluster restore, and **Point-in-Time Recovery (PITR)** to any second/LSN.
- **Use native Incremental Backups for large clusters:** Enable `summarize_wal = on`, take periodic full backups with `pg_basebackup`, take fast daily incremental backups with `--incremental=prev/backup_manifest`, and reconstruct a standalone data directory with `pg_combinebackup`. Monitor full vs. incremental progress via PG 19's `pg_stat_progress_basebackup.backup_type`.
- **An untested backup is not a backup:** Always validate physical backups with `pg_verifybackup` (verifies `backup_manifest` checksums and WAL presence) and run periodic automated restore drills.

### 2. PITR & WAL Archiving (Ch. 25.3, Ch. 49)
- **Never overwrite existing WAL files in `archive_command`:** Check existence first or use an atomic archive tool / C `archive_library` (Ch. 49) that fsyncs and returns non-zero on failure so PostgreSQL retries.
- **Use `recovery_target_action = 'pause'` during incident recovery:** Lets you inspect restored state with read-only queries before calling `SELECT pg_wal_replay_resume();` (or adjusting `recovery_target_time`) to avoid accidentally promoting past the wrong timestamp.
- **Keep `recovery_target_timeline = 'latest'` (default):** Ensures recovery follows timeline switches cleanly across prior promotions.

### 3. Streaming Replication, Slots & Failover (Ch. 26)
- **Bound every physical replication slot with `max_slot_wal_keep_size` (and `idle_replication_slot_timeout`):** An offline standby holding an unbounded replication slot prevents WAL recycling and will **fill the primary's disk** until the database crashes!
- **Understand `synchronous_standby_names` trade-offs:** `ANY 1 (s1, s2)` with `synchronous_commit = on` guarantees zero committed data loss (RPO = 0) on single-node failure; never run `synchronous_commit = on` with only 1 standby unless you accept write stalls when that standby is down.
- **Use `pg_rewind` (requires `wal_log_hints = on` or data checksums) to rejoin a former primary as a standby** without copying the entire data directory.
- **Use PG 19 `WAIT FOR LSN`** on async standbys for read-your-writes consistency without paying synchronous-commit latency on every write.

## Quick Verification Commands

```sh
# 1. Take a verified full base backup and an incremental follow-up
pg_basebackup -D /backups/full_mon -X stream -c fast --manifest-checksums=SHA256
pg_basebackup -D /backups/incr_tue --incremental=/backups/full_mon/backup_manifest -X stream
pg_combinebackup /backups/full_mon /backups/incr_tue -o /backups/restored_tue
pg_verifybackup /backups/restored_tue
```

```sql
-- 2. Inspect streaming standbys and WAL lag on the primary
SELECT application_name, client_addr, state, sync_state,
       pg_wal_lsn_diff(pg_current_wal_lsn(), replay_lsn) AS replay_lag_bytes
FROM pg_stat_replication;
```

## References
- [Logical Dumps, Physical & Incremental Backups & Verification](./references/logical-and-physical-backups.md) — `pg_dump`/`pg_restore`, PG 19 `pg_read_all_data` large objects, `pg_basebackup`, `summarize_wal`, `pg_combinebackup`, `pg_verifybackup`, and manifests.
- [WAL Archiving, Archive Modules & Point-in-Time Recovery (PITR)](./references/pitr-and-wal-archiving.md) — `archive_mode`/`archive_library`, `restore_command`, `recovery_target_*`, `recovery.signal` vs `standby.signal`, and timeline history.
- [Streaming Replication, Sync Standbys, Slots & Failover (`pg_rewind`)](./references/streaming-replication-and-ha.md) — Async vs sync `FIRST`/`ANY`, replication slot disk safety, `hot_standby_feedback`, cascading replicas, `pg_rewind`, and PG 19 `WAIT FOR LSN`.
