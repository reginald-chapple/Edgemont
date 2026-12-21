# WAL Archiving, Archive Modules & Point-in-Time Recovery (PITR)

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 25.3 Continuous Archiving and PITR* and *Ch. 49 Archive Modules*).

## 1. Continuous WAL Archiving

```ini
# postgresql.conf
wal_level = replica             # or logical
archive_mode = on               # 'always' if standbys should also archive
# Option A: Shell archive command (must NOT overwrite existing files; must fsync!)
archive_command = 'test ! -f /wal_archive/%f && cp %p /wal_archive/%f'
# Option B: C archive module (faster, avoids fork/exec per 16MB WAL segment; Ch. 49)
# archive_library = 'basic_archive'
archive_timeout = '5min'        # bounds max RPO on low-write databases
```

- **Monitoring archive health:** Check `pg_stat_archiver` (`archived_count`, `failed_count`, `last_failed_wal`, `last_failed_time`). A persistently failing `archive_command` causes `pg_wal/` to grow unbounded until disk exhaustion!
- **Archive Modules (Ch. 49):** Replace shell `archive_command` with an in-process shared library (`archive_library`) to eliminate per-segment process spawn overhead on high-write systems.

## 2. Point-in-Time Recovery (PITR) Runbook

To restore a cluster to an exact timestamp, transaction, LSN, or named restore point (`SELECT pg_create_restore_point('before_migration');`):

1. **Stop PostgreSQL** (or restore onto an isolated recovery host) and populate `PGDATA` from a verified full/combined base backup.
2. **Create `PGDATA/recovery.signal`** (empty file—tells PostgreSQL to recover to target and stop/promote; do **not** create `standby.signal`).
3. **Configure recovery parameters** in `postgresql.auto.conf`:
   ```ini
   restore_command = 'cp /wal_archive/%f %p'
   recovery_target_time = '2026-12-14 02:15:00+00'
   # Alternatives: recovery_target_lsn, recovery_target_xid, recovery_target_name, recovery_target = 'immediate'
   recovery_target_inclusive = true
   recovery_target_timeline = 'latest'
   recovery_target_action = 'pause'   # safest! Inspect data before promoting
   ```
4. **Start PostgreSQL** and wait for recovery to pause at the target.
5. **Verify data** with read-only `SELECT` queries:
   - If the timestamp is right, promote with `SELECT pg_wal_replay_resume();` (or `pg_ctl promote`) — PostgreSQL removes `recovery.signal`, increments the **timeline ID**, and opens for read-write traffic.
   - If you stopped too early, stop PostgreSQL, adjust `recovery_target_time` forward, and restart.

## 3. Timelines & `.history` Files

Every PITR recovery or standby promotion increments the cluster's **timeline ID** (e.g., timeline `1` -> `2`), writing a `.history` file in `pg_wal` and the archive. This prevents newly generated WAL after recovery from overwriting original-timeline WAL segments, allowing you to recover to a *different* point on timeline 1 if needed.
