# Upgrade Runbooks (`pg_upgrade` & Logical) & Appendix K Hard Limits

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 18.6 Upgrading*, *Appendix E.1.3.8 Server Applications*, and *Appendix K PostgreSQL Limits*).

## 1. Major-Version Upgrade Checklist (`pg_upgrade`)

1. **Dry-run check first (zero downtime):**
   ```sh
   pg_upgrade --check \
     -b /usr/lib/postgresql/18/bin -B /usr/lib/postgresql/19/bin \
     -d /var/lib/postgresql/18/main -D /var/lib/postgresql/19/main
   ```
2. **Choose transfer mode:**
   - `--clone` (fastest safe copy on CoW filesystems like XFS/Btrfs/APFS)
   - `--link` (instant hard links—fast rollback requires taking a backup first!)
   - `--swap` (moves data files directly—fastest, destructive to old cluster)
3. **PG 19 `pg_upgrade` improvements:**
   - Faster large-object metadata copying.
   - Allows non-default tablespaces stored inside `PGDATA` (previously errored).
   - `pg_dump` now preserves **restorable extended statistics** (`CREATE STATISTICS` data), reducing cold-planner shocks after upgrade!
4. **Immediate post-upgrade steps:**
   - Run `vacuumdb --all --analyze-in-stages -j 4` (PG 19 automatically analyzes partitioned tables too; test with `--dry-run` first if desired).
   - Reindex FTS, `pg_trgm`, and `fuzzystrmatch` indexes if upgrading a non-`libc` database.
   - Re-enable monitoring & verify `pg_stat_statements` / `pg_plan_advice` / `pg_stash_advice` in `shared_preload_libraries`.

## 2. Near-Zero-Downtime Upgrade via Logical Replication (`pg_createsubscriber`)

- Use logical replication when you cannot afford a `pg_upgrade` maintenance window or are simultaneously migrating OS/CPU architecture/locale provider.
- `pg_createsubscriber` converts an existing physical standby into a logical replica rapidly; PG 19 adds `-l`/`--logdir`, stores recovery config cleanly in `pg_createsubscriber.conf`, and ignores already-existing publications.

## 3. PostgreSQL 19 Hard Limits (Appendix K)

| Resource | Hard Limit | Notes |
|---|---|---|
| Database size | Unlimited | Bounded by OS/storage |
| Number of databases | 4,294,950,911 | 32-bit OID space |
| Relations per database | 1,431,650,303 | Practical limit much lower (catalog/fs) |
| Single table/relation size | **32 TB** | With default 8 KB `BLCKSZ` (partition before hitting TB scale!) |
| Columns per table | **1,600** | Further limited by tuple fitting on 1 page (~8 KB) |
| `CHECK` constraints per table | 32,767 | `pg_class.relchecks` |
| Columns in a result set | 1,664 | — |
| Single field value size | **1 GB** | Compressed/out-of-line via TOAST |
| Indexes per table | Unlimited | Keep minimal to avoid write amplification |
| Columns per index | **32** | Compile-time constant |
| Partition key columns | **32** | Compile-time constant |
| Identifier length | **63 bytes** | Silently truncated beyond 63 bytes |
| Function arguments | **100** | Compile-time constant |
| Query parameters (`$1`..`$N`) | **65,535** | Wire-protocol 16-bit parameter count (use `= ANY($1::type[])` instead of huge `IN (...)`!) |
