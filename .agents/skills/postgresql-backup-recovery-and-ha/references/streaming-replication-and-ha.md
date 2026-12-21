# Streaming Replication, Sync Standbys, Slots & Failover (`pg_rewind`)

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 26 High Availability, Load Balancing, and Replication*, *Part VI `pg_rewind`/`WAIT`*, and *Appendix E.1 Release 19*).

## 1. Setting Up Physical Streaming Replication

On the **primary**:
```sql
CREATE ROLE replicator WITH REPLICATION LOGIN PASSWORD '...';
```
```ini
# primary postgresql.conf
wal_level = replica
max_wal_senders = 10
max_replication_slots = 10
wal_log_hints = on                 # required for pg_rewind (automatic if data checksums enabled)
max_slot_wal_keep_size = '50GB'    # CRITICAL: prevents offline standby from filling primary disk!
idle_replication_slot_timeout = '2d'
```

On the **standby** (bootstrapped via `pg_basebackup -R -C -S standby_1 ...`, which creates `standby.signal` and writes `primary_conninfo` + `primary_slot_name` into `postgresql.auto.conf`):
```ini
# standby postgresql.conf
hot_standby = on
max_standby_streaming_delay = '30s'  # caps replay pause for long standby reads
# hot_standby_feedback = on          # prevents query cancellation, BUT can cause primary bloat!
```

## 2. Asynchronous vs. Synchronous Replication

| `synchronous_commit` | Durability Guarantee | Latency Impact |
|---|---|---|
| `off` | Local memory only (async flush) | Lowest (possible ms of loss on crash) |
| `local` | Flushed to primary disk only | Low (ignores `synchronous_standby_names`) |
| `remote_write` | Written to standby OS cache | Medium (survives PG crash, not simultaneous OS crash) |
| `on` (default when `synchronous_standby_names` set) | Flushed to primary **and** standby disk | Medium–High (RPO = 0) |
| `remote_apply` | Replayed & visible to standby queries | Highest (immediate read-your-writes on sync standby) |

- **Quorum syntax (`ANY k`):** `synchronous_standby_names = 'ANY 1 (standby_a, standby_b)'` commits as soon as *any one* standby confirms—providing zero data loss while remaining available if one standby is down for maintenance!
- **Read-your-writes without `remote_apply` overhead (PG 19):** Keep writes fast with async replication (or `synchronous_commit = on`) and use PG 19's `WAIT FOR LSN '<lsn>' WITH (MODE 'standby_replay', TIMEOUT '2s', NO_THROW)` on the standby only for requests that require read-your-writes!

## 3. Failover, Promotion & Rejoining with `pg_rewind`

1. **Promote standby:** `pg_ctl promote -D $PGDATA` (or `SELECT pg_promote();`).
2. **Prevent split-brain:** Fence the old primary (stop service / revoke network access / update VIP or load balancer) **before** promoting a standby! Use an automated HA orchestrator (e.g., Patroni) for production consensus-backed failover.
3. **Rejoin the old primary fast with `pg_rewind`:**
   ```sh
   # Run against stopped old primary, pointing to the newly promoted primary
   pg_rewind --target-pgdata=/var/lib/postgresql/data \
             --source-server="host=new-primary port=5432 user=rewind_user dbname=postgres"
   touch /var/lib/postgresql/data/standby.signal
   ```
   - `pg_rewind` copies only blocks diverged since the split—turning a 2 TB re-sync from hours into seconds. Requires `wal_log_hints = on` or data checksums.

## 4. Cascading Replication & Slot Synchronization

- **Cascading standbys:** Point downstream read replicas' `primary_conninfo` at an upstream standby instead of the primary to offload primary WAL sender CPU/network bandwidth.
- **Logical failover slot sync:** Enable `sync_replication_slots = on` on standbys and mark primary logical slots `failover = true` so logical subscribers seamlessly survive physical failover without re-snapshotting. PG 19 adds `slotsync_skip_count`, `slotsync_last_skip`, and `slotsync_skip_reason` to `pg_replication_slots` / `pg_stat_replication_slots` for diagnosing sync skips.
