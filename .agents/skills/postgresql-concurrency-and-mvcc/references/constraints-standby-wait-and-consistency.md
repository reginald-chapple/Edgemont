# Database-Enforced Invariants, PG 19 `WAIT FOR LSN` & Two-Phase Commit

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 13.4 Data Consistency Checks at the Application Level*, *Ch. 67.4 Two-Phase Transactions*, and *Part VI `WAIT`*).

## 1. Why Application-Level Consistency Checks Fail Under MVCC

A classic bug in `READ COMMITTED` and `REPEATABLE READ`:
```sql
-- BROKEN under concurrency!
-- Tx A and Tx B both execute Step 1 before either commits Step 2:
SELECT count(*) FROM bookings
WHERE room_id = $1 AND during && $requested_range; -- Both see 0!

INSERT INTO bookings (room_id, during) VALUES ($1, $requested_range); -- Both succeed!
```
Because MVCC snapshots do not see uncommitted inserts from concurrent transactions, application-level "check-then-insert" logic **always races** unless backed by one of three database mechanisms:
1. **Schema constraints (best—works at any isolation level):**
   - `UNIQUE` / partial `UNIQUE INDEX ... WHERE active`
   - `EXCLUDE USING gist (room_id WITH =, during WITH &&) WHERE (canceled_at IS NULL)`
   - Temporal `PRIMARY KEY (entity_id, valid_at WITHOUT OVERLAPS)`
   - Handle `23505` (`unique_violation`) or `23P01` (`exclusion_violation`) cleanly (or use `INSERT ... ON CONFLICT`).
2. **Parent-row serialization lock:** Lock a shared parent entity row (`SELECT 1 FROM rooms WHERE id = $1 FOR NO KEY UPDATE`) before checking and inserting child rows. Simple and fast when contention is naturally per-parent.
3. **`SERIALIZABLE` isolation + `40001` retry loop:** Required for arbitrary cross-table/cross-row invariants that cannot be expressed as a single constraint or parent lock.

## 2. Read-Your-Writes Consistency on Standbys: PG 19 `WAIT FOR LSN`

When routing writes to a primary and reads to asynchronous streaming standbys, a client that writes and immediately reads from a standby can observe stale data. **PostgreSQL 19** introduces the native `WAIT` SQL command to solve this cleanly without polling loops!

### Synopsis
```sql
WAIT FOR LSN 'lsn'
    [ WITH ( option [, ...] ) ]
-- options:
--   MODE 'standby_replay' | 'standby_write' | 'standby_flush' | 'primary_flush'
--   TIMEOUT 'timeout'   (e.g., '5s', '500ms'; 0 or omitted = wait indefinitely)
--   NO_THROW            (return status string instead of raising error on timeout/promotion)
```

### Modes
| Mode | Where Valid | Guarantees When Complete |
|---|---|---|
| `standby_replay` (default) | Standby (in recovery) | WAL up to `lsn` has been **replayed** (`pg_last_wal_replay_lsn() >= lsn`); reads immediately see the write |
| `standby_write` | Standby (in recovery) | WAL up to `lsn` has been written to OS page cache on standby (not yet fsynced or replayed) |
| `standby_flush` | Standby (in recovery) | WAL up to `lsn` has been fsynced to disk on standby (not necessarily replayed) |
| `primary_flush` | Primary | WAL up to `lsn` has been flushed to disk on the primary |

### End-to-End Application Pattern
```sql
-- 1. On PRIMARY (at end of write transaction):
COMMIT;
SELECT pg_current_wal_lsn(); -- Returns e.g. '0/24B89A10' (store in user session/cookie/token)

-- 2. On STANDBY (before reading):
WAIT FOR LSN '0/24B89A10' WITH (MODE 'standby_replay', TIMEOUT '2s', NO_THROW);
-- Returns status string: 'success', 'timeout', or 'not in recovery'
-- If 'timeout', fall back to reading from the primary; if 'success', query the standby!
```
- Without `NO_THROW`, exceeding `TIMEOUT` or having the standby promoted to primary mid-wait raises an SQL error.
- `WAIT FOR LSN` must be executed outside a transaction block that already holds a snapshot if you want the subsequent `SELECT` to see the replayed state (in `READ COMMITTED`, each statement takes a fresh snapshot after `WAIT` completes).

## 3. Two-Phase Commit (`PREPARE TRANSACTION`) Caveats (Ch. 67.4)

- `PREPARE TRANSACTION 'gid'` persists a transaction's state and locks to disk so an external distributed transaction manager (XA) can issue `COMMIT PREPARED 'gid'` or `ROLLBACK PREPARED 'gid'`.
- **Disabled by default (`max_prepared_transactions = 0`) for good reason:** An orphaned prepared transaction holds its locks and MVCC horizon **indefinitely across server restarts**, blocking `VACUUM` and eventually halting the database due to XID wraparound!
- **Recommendation:** Avoid 2PC for microservices; prefer the **Transactional Outbox** pattern with idempotent consumers. If 2PC is genuinely required, continuously monitor `pg_prepared_xacts` and alert on any prepared transaction older than a few seconds.
