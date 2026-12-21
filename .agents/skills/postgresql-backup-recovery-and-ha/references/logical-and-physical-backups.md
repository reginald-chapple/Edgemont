# Logical Dumps, Physical & Incremental Backups & Verification

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 25 Backup & Restore*, *Ch. 70 Backup Manifest Format*, and *Part VI `pg_dump`/`pg_restore`/`pg_basebackup`/`pg_combinebackup`/`pg_verifybackup`*).

## 1. Logical Backups (`pg_dump` / `pg_restore` / `pg_dumpall`)

- **Always prefer directory (`-Fd`) or custom (`-Fc`) format over plain SQL (`-Fp`):** Supports compression, parallel dump/restore (`-j N`), and selective object restore (`-t table`, `-n schema`).
  ```sh
  # Capture cluster-wide roles & tablespaces separately
  pg_dumpall --globals-only > globals.sql

  # Parallel directory-format dump (4 workers, zstd compression)
  pg_dump -Fd -j 4 --compress=zstd -f /backups/app_dump appdb

  # Parallel restore into a fresh database
  pg_restore -Fd -j 4 -d appdb_restored --no-owner --exit-on-error /backups/app_dump
  ```
- **Non-superuser dumps (PG 19 enhancement):** Grant `pg_read_all_data` to a dedicated backup role—in PostgreSQL 19, `pg_read_all_data` also permits reading **large objects**, enabling full non-superuser `pg_dump` without `SUPERUSER`.
- **PG 19 dump compatibility note:** Dumps created by pre-PG 19 `pg_dump` with `standard_conforming_strings = off` will not load into PG 19—always use PG 19's `pg_dump` when migrating into PG 19.

## 2. Physical Full & Incremental Backups (`pg_basebackup` + `pg_combinebackup`)

Physical backups copy the raw cluster data directory at the block level and are required for PITR and fast recovery of multi-hundred-GB/TB databases.

### Enabling Native Incremental Backups
```ini
# postgresql.conf
wal_level = replica
summarize_wal = on              # required for incremental backups!
wal_summary_keep_time = '10d'   # keep summaries longer than your full-backup interval
```

```sh
# Sunday: Full base backup (writes backup_manifest automatically)
pg_basebackup -h primary -U replicator -D /backups/sun_full \
    -X stream -c fast --manifest-checksums=SHA256

# Monday: Incremental backup referencing Sunday's manifest
pg_basebackup -h primary -U replicator -D /backups/mon_incr \
    --incremental=/backups/sun_full/backup_manifest -X stream

# Tuesday: Incremental backup chaining from Monday's manifest
pg_basebackup -h primary -U replicator -D /backups/tue_incr \
    --incremental=/backups/mon_incr/backup_manifest -X stream

# Reconstruct a complete standalone data directory (use --clone or --copy-file-range on CoW FS!)
pg_combinebackup /backups/sun_full /backups/mon_incr /backups/tue_incr -o /backups/restored_tue
```
- **Monitoring:** Query `pg_stat_progress_basebackup`—PG 19 adds the **`backup_type`** column (`full` or `incremental`).

## 3. Verifying Backups (`pg_verifybackup` & Backup Manifests)

Every `pg_basebackup` and `pg_combinebackup` produces a `backup_manifest` (JSON file listing every file, size, checksum, and WAL range).
```sh
# Verify all files, checksums, and included WAL against the manifest
pg_verifybackup /backups/restored_tue
```
- Run `pg_verifybackup` automatically after every backup and before every restore.
- For production-grade automated backups with S3/GCS encryption, retention, and parallel WAL archiving, consider established ecosystem tools (e.g., `pgBackRest` or `Barman`) built on these same PostgreSQL physical backup/WAL primitives.
