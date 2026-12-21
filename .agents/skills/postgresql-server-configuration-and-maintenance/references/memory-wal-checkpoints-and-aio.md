# Memory, WAL, Checkpoints, AIO & `postgresql.conf` Tuning

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 18 Server Setup & Operation*, *Ch. 19 Server Configuration*, *Ch. 28 Reliability & WAL*, and *Appendix E.1 Release 19*).

## 1. Core Memory & Connection Parameters

| Parameter | Baseline Starting Point | Notes & Traps |
|---|---|---|
| `shared_buffers` | **25% of RAM** (e.g., 4–32 GB) | Enable `huge_pages = try` (or `on` on Linux) when `shared_buffers >= 8GB` to slash TLB misses |
| `effective_cache_size` | **50–75% of RAM** | Planner hint only (allocates zero memory) |
| `work_mem` | `16MB`–`64MB` (OLTP) | Allocated **per sort/hash node**, not per connection! Raise per-session for heavy reports |
| `maintenance_work_mem` | `512MB`–`2GB` | Used by `VACUUM`, `CREATE INDEX`, `REINDEX`, `ALTER TABLE ADD FOREIGN KEY` |
| `autovacuum_work_mem` | `-1` (inherits `maintenance_work_mem`) | Cap explicitly if `autovacuum_max_workers` is high |
| `max_connections` | Keep low (`100`–`300`) | Put a connection pooler (PgBouncer/Odyssey) in front of PostgreSQL rather than setting `max_connections = 2000` |

## 2. WAL & Checkpoint Tuning (Ch. 28, Ch. 19.5)

Poorly tuned checkpoints cause periodic I/O storms (forced checkpoints before `checkpoint_timeout` expires).

```ini
# postgresql.conf — balanced production WAL/checkpoint baseline
wal_compression = zstd          # cuts WAL volume & full-page write I/O significantly
max_wal_size = 8GB              # raise higher (16GB-64GB) on write-heavy workloads
min_wal_size = 2GB              # keeps recycled WAL segments pre-allocated
checkpoint_timeout = 15min      # 15-30min spreads full-page writes over longer windows
checkpoint_completion_target = 0.9
log_checkpoints = on            # ALWAYS enable to spot forced (num_requested) checkpoints!
```

- **Diagnosing checkpoint pressure:** Inspect `pg_stat_checkpointer` (`num_timed` vs `num_requested`). If `num_requested` dominates, `max_wal_size` is too small for your write rate!
- **PG 19 `CHECKPOINT` options:** Manual checkpoints accept `CHECKPOINT (MODE 'fast' | 'spread', FLUSH_UNLOGGED true | false)`.
- **WAL durability settings:**
  - `fsync = on` and `full_page_writes = on`: **Non-negotiable in production** (disabling risks unrecoverable corruption after power loss/OS crash).
  - `synchronous_commit = on` (default): Safe durability. Setting `synchronous_commit = off` **per-session/transaction** (`SET LOCAL synchronous_commit = off;`) is corruption-safe (at most loses the last few hundred ms of commits on crash) and useful for non-critical telemetry/logs.

## 3. Asynchronous I/O (AIO) & Storage (PG 19)

- **PG 19 automatic I/O worker scaling:** PostgreSQL 19 automatically scales the number of I/O worker processes to match concurrent read demand—reducing manual `io_workers` guesswork while improving sequential/bitmap/vacuum read throughput.
- Tune `effective_io_concurrency` (for bitmap heap scans) and `maintenance_io_concurrency` (for `VACUUM`/recovery) to match NVMe/SSD queue depth (typically `16`–`200`).

## 4. Configuration Management & PG 19 SNI

- **Prefer `ALTER SYSTEM SET ...` + `SELECT pg_reload_conf();`** (writes to `postgresql.auto.conf`, surviving package upgrades) over hand-editing `postgresql.conf`, or manage `postgresql.conf` via `include_dir = 'conf.d'`.
- **Check whether a GUC requires restart vs. reload:**
  ```sql
  SELECT name, setting, unit, context, pending_restart
  FROM pg_settings
  WHERE name IN ('shared_buffers', 'max_wal_size', 'work_mem', 'log_lock_waits');
  ```
  - `postmaster` = requires server restart; `sighup` = reload (`pg_reload_conf()`); `superuser`/`user` = changeable per session.
- **PG 19 list-GUC clearing:** List-valued server variables can now be explicitly cleared by setting them to `NULL`.
- **PG 19 Server-side SNI (`PGDATA/pg_hosts.conf`):** Configure multiple hostname -> TLS certificate/key pairs in `pg_hosts.conf` so a single PostgreSQL server can present distinct certificates per client SNI hostname.
