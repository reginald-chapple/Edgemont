---
name: postgresql-logical-replication-and-cdc
description: >-
  Guides PostgreSQL 19 logical replication and Change Data Capture (CDC):
  PG 19 online logical replication activation from wal_level = replica
  (effective_wal_level), PG 19 logical replication of sequences, publications
  with row filters and column lists, REPLICA IDENTITY, conflict detection
  (retain_dead_tuples / update_deleted, sync_table_error_count,
  sync_seq_error_count), per-subscription wal_receiver_timeout, logical
  decoding (pgoutput, logical_decoding_work_mem, mem_exceeded_count), and
  replication origins. Use when setting up logical replication, zero-downtime
  upgrades, or CDC pipelines.
---

# PostgreSQL 19 Logical Replication & CDC

Authoritative logical-replication, sequence-sync, and logical-decoding/CDC guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 29 Logical Replication*, *Ch. 47 Logical Decoding*, *Ch. 48 Replication Progress Tracking*, and *Appendix E.1 Release 19*).

> **Scope Distinction:** Use **`postgresql-logical-replication-and-cdc`** for publications, subscriptions, sequence replication, conflict handling, and logical decoding/CDC slots. Use **`postgresql-backup-recovery-and-ha`** for physical streaming replication, PITR, and failover; **`postgresql-server-configuration-and-maintenance`** for WAL sizing and autovacuum; and **`postgresql-19-migration-and-whats-new`** for end-to-end PG 19 upgrade checklists.

## High-Priority Logical Replication & CDC Rules

### 1. PG 19 Online Enablement & Sequence Replication (Ch. 29, Appendix E.1)
- **No server restart required from `wal_level = replica` in PG 19:** When `wal_level = replica`, PostgreSQL 19 automatically elevates logical WAL logging on demand as soon as a logical replication slot is created! Check the live effective level via `SHOW effective_wal_level;` (or `pg_control_checkpoint()`).
- **Logical replication of sequences is native in PG 19:** Publish sequences (`CREATE PUBLICATION ... FOR ALL SEQUENCES`) and sync sequence state to subscribers (eliminating the historic post-switchover primary-key collision bug during logical upgrades!). Sequence sync errors are tracked separately in `pg_stat_subscription_stats.sync_seq_error_count` (table errors moved to `sync_table_error_count`).

### 2. Schema, `REPLICA IDENTITY` & Filtering Rules (Ch. 29.1–29.4)
- **Every replicated table receiving `UPDATE`/`DELETE` MUST have a `PRIMARY KEY` or explicit `REPLICA IDENTITY`:** Without one, `UPDATE`/`DELETE` on the publisher fails if published! Prefer `PRIMARY KEY` (default) or `USING INDEX idx_unique_not_null`; avoid `REPLICA IDENTITY FULL` on wide tables unless required (it logs full before-images of every column into WAL and forces sequential scans on the subscriber).
- **DDL is NOT replicated automatically:** Apply schema migrations to subscribers **before** publishers (additive changes first: add nullable column on subscriber -> publisher -> backfill -> drop old column on publisher -> subscriber).
- **Use row filters & column lists** (`CREATE PUBLICATION ... FOR TABLE orders (id, status, total) WHERE (region = 'us')`) to reduce network/WAL decoding load and protect sensitive columns.

### 3. Conflict Handling, Slot Safety & Logical Decoding (Ch. 29.5, Ch. 47–48)
- **Always bound logical slots with `max_slot_wal_keep_size` and `idle_replication_slot_timeout`:** A stalled CDC consumer or broken subscription stops WAL recycling on the primary just like a physical slot!
- **Detect update-vs-delete conflicts accurately in PG 19:** Enable `retain_dead_tuples` on subscriptions that need reliable `update_deleted` conflict detection (reported in `pg_stat_subscription_stats.update_deleted`).
- **Watch `logical_decoding_work_mem` spills in PG 19:** Monitor `pg_stat_replication_slots.mem_exceeded_count` (new in PG 19) and `spill_txns`/`spill_bytes`; raise `logical_decoding_work_mem` or enable `streaming = parallel` on subscriptions for large transactions.

## Quick Verification SQL

```sql
-- 1. Check effective WAL level (PG 19) and logical slot health/spills
SHOW effective_wal_level;
SELECT slot_name, active, pg_wal_lsn_diff(pg_current_wal_lsn(), restart_lsn) AS retained_bytes
FROM pg_replication_slots WHERE slot_type = 'logical';

-- 2. Inspect subscription stats including PG 19 sequence errors & update_deleted
SELECT subname, apply_error_count, sync_table_error_count, sync_seq_error_count, update_deleted
FROM pg_stat_subscription_stats;
```

## References
- [Publications, Subscriptions, Row Filters & PG 19 Sequence Replication](./references/publications-subscriptions-and-sequences.md) — Online `wal_level = replica` activation, `FOR ALL SEQUENCES`, row filters/column lists, `REPLICA IDENTITY`, and `CREATE SUBSCRIPTION ... SERVER`.
- [Conflicts, DDL Evolution & Zero-Downtime Logical Upgrades](./references/conflicts-ddl-and-operations.md) — `disable_on_error`, `ALTER SUBSCRIPTION ... SKIP`, PG 19 `retain_dead_tuples`/`update_deleted`, safe DDL rollout order, and logical upgrade workflow.
- [Logical Decoding, `pgoutput`, Replication Origins & CDC Consumers](./references/logical-decoding-and-cdc.md) — `pgoutput`, `logical_decoding_work_mem` & PG 19 `mem_exceeded_count`, `streaming = parallel`, two-phase decoding, and replication origins.
