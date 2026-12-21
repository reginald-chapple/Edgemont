---
name: postgresql-concurrency-and-mvcc
description: >-
  Guides PostgreSQL 19 MVCC, transaction isolation levels, explicit locking,
  deadlock prevention, database-enforced invariants, and standby read-your-writes
  consistency: READ COMMITTED re-evaluation vs REPEATABLE READ snapshot isolation
  vs SERIALIZABLE (SSI) 40001 retry loops, table/row lock modes (FOR UPDATE,
  FOR NO KEY UPDATE, FOR SHARE, SKIP LOCKED, NOWAIT), advisory locks,
  deterministic lock ordering, UNIQUE/EXCLUDE/WITHOUT OVERLAPS concurrency
  guards, PG 19 WAIT FOR LSN (standby_replay/write/flush, TIMEOUT, NO_THROW),
  and PG 19 max_locks_per_transaction default 128. Use when designing
  transactional workflows, job queues, locking, or diagnosing deadlocks.
---

# PostgreSQL 19 Concurrency Control, MVCC & Locking

Authoritative concurrency, isolation, locking, and consistency guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 13 Concurrency Control*, *Ch. 67 Transaction Processing*, *Part VI `WAIT`/`LOCK`/`SET TRANSACTION`*, and *Appendix F `pgrowlocks`*).

> **Scope Distinction:** Use **`postgresql-concurrency-and-mvcc`** for MVCC snapshots, isolation levels, explicit row/table/advisory locks, deadlocks, `SKIP LOCKED` queues, and PG 19 `WAIT FOR LSN`. Use **`postgresql-schema-and-ddl`** for `EXCLUDE`/`WITHOUT OVERLAPS` DDL and online migration locks; **`postgresql-queries-and-dml`** for `INSERT ... ON CONFLICT DO SELECT` and `MERGE`; **`postgresql-monitoring-and-troubleshooting`** for live lock-tree debugging in `pg_locks`/`pg_stat_activity`; and **`postgresql-backup-recovery-and-ha`** for streaming replication architecture.

## High-Priority Concurrency & Locking Rules

### 1. MVCC & Transaction Isolation Levels (Ch. 13.1–13.2, 13.5)
- **Readers never block writers, and writers never block readers:** MVCC gives every query a consistent snapshot, but **concurrent writers updating the same row serialize** (second writer waits for the first to commit or roll back).
- **Choose the right isolation level:**
  - **`READ COMMITTED` (default):** Each statement sees a fresh snapshot. Safe for independent single-row updates; vulnerable to **lost updates** (read-modify-write in app code without `FOR UPDATE`) and **non-repeatable reads**.
  - **`REPEATABLE READ`:** Single transaction-wide snapshot. Prevents lost updates (raises `40001` `serialization_failure` on concurrent update conflict), but still permits **write skew** across disjoint rows.
  - **`SERIALIZABLE` (SSI):** Tracks predicate locks (`SIReadLock`) to eliminate write skew and phantom anomalies. **Mandatory rule:** Every `REPEATABLE READ` / `SERIALIZABLE` caller MUST implement an application-level retry loop on `SQLSTATE 40001` (and `40P01` `deadlock_detected`).
- **Use `READ ONLY DEFERRABLE` for heavy consistent reporting under `SERIALIZABLE`:** Waits once for a safe snapshot and then runs with zero SSI overhead and zero risk of serialization failure.

### 2. Explicit Row Locks, Job Queues & Deadlock Prevention (Ch. 13.3)
- **Use `FOR NO KEY UPDATE` instead of `FOR UPDATE` when not modifying primary/unique keys:** `FOR NO KEY UPDATE` does **not** block concurrent `FOR KEY SHARE` locks acquired by foreign-key checks on child tables—eliminating a huge class of phantom lock contention!
- **Build lock-free-feeling worker queues with `FOR UPDATE SKIP LOCKED`:** Workers atomically claim unlocked pending rows without queuing behind each other. Always pair with `ORDER BY` and `LIMIT` on an indexed queue predicate.
- **Prevent deadlocks (`40P01`) via deterministic lock ordering:** Whenever a transaction locks or updates multiple rows (e.g., transferring between two accounts or decrementing multiple SKUs), always lock them in a **canonical sorted order** (e.g., `ORDER BY id ASC`) before mutating.
- **Avoid subtransaction (`SAVEPOINT` / PL/pgSQL `EXCEPTION`) abuse in high-concurrency loops:** Exceeding 64 active subtransactions per backend overflows the `PGPROC` cache into `pg_subtrans`, causing severe system-wide lock contention.

### 3. Database-Enforced Invariants & PG 19 `WAIT FOR LSN` (Ch. 13.4, Part VI `WAIT`)
- **Enforce uniqueness and non-overlap in the database, never via app-level `SELECT` -> `INSERT`:** Under `READ COMMITTED` and `REPEATABLE READ`, two transactions checking "does a conflicting row exist?" both see nothing and both insert! Use `UNIQUE`, `EXCLUDE USING gist`, or temporal `WITHOUT OVERLAPS` constraints (or `SERIALIZABLE`).
- **Use PG 19 `WAIT FOR LSN` for read-your-writes on read replicas:** After committing on the primary, capture `pg_current_wal_lsn()` and execute `WAIT FOR LSN '...' WITH (MODE 'standby_replay', TIMEOUT '5s', NO_THROW)` on the standby before reading.
- **PG 19 `max_locks_per_transaction` default doubled (64 -> 128):** Lock table sizing changed in PG 19; if you previously tuned `max_locks_per_transaction` higher for heavily partitioned workloads, double your configured value to preserve equivalent lock capacity.

## Quick Verification & Diagnostic Patterns

```sql
-- 1. Claim next batch of jobs without blocking other workers
SELECT id, payload
FROM jobs
WHERE status = 'pending' AND run_at <= now()
ORDER BY run_at, id
FOR UPDATE SKIP LOCKED
LIMIT 10;

-- 2. PG 19 read-your-writes wait on a standby replica
WAIT FOR LSN '0/1A2B3C4D' WITH (MODE 'standby_replay', TIMEOUT '3s', NO_THROW);
```

## References
- [MVCC Snapshots, Isolation Levels & SSI Retries](./references/mvcc-and-isolation-levels.md) — `READ COMMITTED` re-evaluation, `REPEATABLE READ` write skew, `SERIALIZABLE` predicate locks, `40001`/`40P01` retry policy, and subtransaction XID hazards.
- [Table/Row Lock Modes, `SKIP LOCKED`, Advisory Locks & Deadlocks](./references/explicit-locking-and-deadlocks.md) — Complete table & row lock conflict matrices, `FOR NO KEY UPDATE`, `NOWAIT`/`SKIP LOCKED`, session vs. transaction advisory locks, and canonical lock ordering.
- [Database-Enforced Invariants, PG 19 `WAIT FOR LSN` & Two-Phase Commit](./references/constraints-standby-wait-and-consistency.md) — Why app-level checks fail under MVCC, `UNIQUE`/`EXCLUDE`/`WITHOUT OVERLAPS`, PG 19 `WAIT FOR LSN` modes/errors, and `PREPARE TRANSACTION` caveats.
