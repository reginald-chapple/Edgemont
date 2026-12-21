# Table/Row Lock Modes, `SKIP LOCKED`, Advisory Locks & Deadlocks

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 13.3 Explicit Locking* and *Appendix F.32 `pgrowlocks`*).

## 1. Table-Level Lock Modes

| Lock Mode | Acquired By | Conflicts With |
|---|---|---|
| `ACCESS SHARE` | `SELECT` | `ACCESS EXCLUSIVE` only |
| `ROW SHARE` | `SELECT FOR UPDATE/SHARE` | `EXCLUSIVE`, `ACCESS EXCLUSIVE` |
| `ROW EXCLUSIVE` | `INSERT`, `UPDATE`, `DELETE`, `MERGE` | `SHARE`, `SHARE ROW EXCLUSIVE`, `EXCLUSIVE`, `ACCESS EXCLUSIVE` |
| `SHARE UPDATE EXCLUSIVE` | `VACUUM` (non-FULL), `ANALYZE`, `CREATE INDEX CONCURRENTLY`, `VALIDATE CONSTRAINT`, `REPACK (CONCURRENTLY)` | `SHARE UPDATE EXCLUSIVE` and higher |
| `SHARE` | `CREATE INDEX` (non-concurrent) | `ROW EXCLUSIVE`, `SHARE UPDATE EXCLUSIVE`, `SHARE ROW EXCLUSIVE`, `EXCLUSIVE`, `ACCESS EXCLUSIVE` |
| `SHARE ROW EXCLUSIVE` | `CREATE TRIGGER`, `ALTER TABLE ... ADD FOREIGN KEY` | `ROW EXCLUSIVE` and higher |
| `EXCLUSIVE` | `REFRESH MATERIALIZED VIEW CONCURRENTLY` | `ROW SHARE` and higher (allows `SELECT`) |
| `ACCESS EXCLUSIVE` | `DROP TABLE`, `TRUNCATE`, `ALTER TABLE` (most forms), `VACUUM FULL`, `REPACK` (non-concurrent) | **All modes** (blocks even `SELECT`) |

- **Queueing hazard:** Even a brief `ACCESS EXCLUSIVE` request that has to wait behind one long `SELECT` immediately blocks *every new `SELECT`* that arrives after it. Always set `SET LOCAL lock_timeout = '2s';` before DDL!

## 2. Row-Level Lock Modes (`SELECT ... FOR ...`)

| Row Lock Mode | Acquired By | Conflicts With |
|---|---|---|
| `FOR UPDATE` | `SELECT ... FOR UPDATE`, `DELETE`, `UPDATE` modifying key columns | `FOR UPDATE`, `FOR NO KEY UPDATE`, `FOR SHARE`, `FOR KEY SHARE` |
| `FOR NO KEY UPDATE` | `SELECT ... FOR NO KEY UPDATE`, `UPDATE` not modifying PK/unique columns | `FOR UPDATE`, `FOR NO KEY UPDATE`, `FOR SHARE` (**NOT** `FOR KEY SHARE`!) |
| `FOR SHARE` | `SELECT ... FOR SHARE` | `FOR UPDATE`, `FOR NO KEY UPDATE` |
| `FOR KEY SHARE` | `SELECT ... FOR KEY SHARE`, internal FK child `INSERT`/`UPDATE` checks | `FOR UPDATE` only |

- **Key performance rule:** When locking a parent row in application code to modify non-key columns (e.g., `status`, `balance`, `quantity`), use **`SELECT ... FOR NO KEY UPDATE`** instead of `FOR UPDATE`. Child-table `INSERT`s referencing that parent via a foreign key take `FOR KEY SHARE` and will proceed without blocking!

## 3. `NOWAIT` and `SKIP LOCKED`

- **`NOWAIT`:** Immediately raises `55P03` (`lock_not_available`) instead of waiting if a target row is locked. Ideal for fail-fast interactive reservations.
- **`SKIP LOCKED`:** Silently skips rows locked by other transactions. Ideal for concurrent job queues / outbox relays:
  ```sql
  WITH claimed AS (
      SELECT id
      FROM outbox_events
      WHERE published_at IS NULL
      ORDER BY id
      FOR UPDATE SKIP LOCKED
      LIMIT 50
  )
  UPDATE outbox_events o
  SET claimed_at = now()
  FROM claimed c
  WHERE o.id = c.id
  RETURNING o.*;
  ```
- **Caveat:** Never use `SKIP LOCKED` for queries that require a globally consistent count or sum—it intentionally returns an incomplete view of the table.

## 4. Advisory Locks

Application-defined 64-bit (`bigint`) or `(int4, int4)` cooperative locks—never enforced by PostgreSQL automatically, fast, zero table/MVCC bloat:

- **Transaction-scoped (strongly preferred with connection pools!):**
  - `pg_advisory_xact_lock(key)` / `pg_try_advisory_xact_lock(key)`
  - `pg_advisory_xact_lock_shared(key)` / `pg_try_advisory_xact_lock_shared(key)`
  - Automatically released on `COMMIT` or `ROLLBACK`.
- **Session-scoped (`pg_advisory_lock` / `pg_advisory_unlock`):**
  - **Dangerous with transaction-mode connection poolers (PgBouncer)!** A lock acquired on one pooled backend can leak onto another client's session if not explicitly unlocked. Use only on dedicated session connections (e.g., migration runners).

## 5. Deadlock Prevention (`40P01`)

PostgreSQL's deadlock detector runs after `deadlock_timeout` (default `1s`) and aborts one participant with `SQLSTATE 40P01`.
1. **Canonical lock order:** Always lock rows in a fixed deterministic order across all code paths:
   ```sql
   -- Lock both accounts in ascending ID order before debit/credit
   SELECT id, balance_cents
   FROM accounts
   WHERE id = ANY(ARRAY[$from_id, $to_id])
   ORDER BY id ASC
   FOR NO KEY UPDATE;
   ```
2. **Batch `UPDATE`/`DELETE` order:** When updating multiple rows from a `VALUES` list or subquery, lock them via a sorted subquery first (`WHERE id IN (SELECT id FROM items WHERE ... ORDER BY id FOR NO KEY UPDATE)`).
3. **Keep transactions short:** Never hold row locks across network I/O, HTTP calls, or user think-time. Set `idle_in_transaction_session_timeout` (e.g., `'30s'`) to terminate abandoned transactions automatically.
4. **PG 19 `max_locks_per_transaction`:** Default increased from `64` to `128` due to internal lock sizing changes—if you tune it for heavily partitioned tables, double previous values.
