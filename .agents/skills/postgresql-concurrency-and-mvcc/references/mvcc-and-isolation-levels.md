# MVCC Snapshots, Isolation Levels & SSI Retries

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 13.1–13.2, 13.5–13.7* and *Ch. 67 Transaction Processing*).

## 1. How MVCC Works

Every tuple carries creation (`xmin`) and expiration/deletion (`xmax`) transaction IDs. Each statement (under `READ COMMITTED`) or transaction (under `REPEATABLE READ` / `SERIALIZABLE`) takes a **snapshot** listing which transaction IDs were committed at that instant.
- **No read locks on rows:** `SELECT` never blocks `INSERT`/`UPDATE`/`DELETE`, and writes never block `SELECT`.
- **Update = delete old version + insert new version:** Old versions remain visible to active snapshots until `VACUUM` reclaims them—which is why long-running idle-in-transaction sessions cause severe table/index bloat!

## 2. Isolation Levels Comparison

| Isolation Level | Dirty Read | Non-Repeatable Read | Phantom Read | Serialization Anomaly (Write Skew) | Retry Required on `40001`? |
|---|---|---|---|---|---|
| `READ COMMITTED` (default) | Impossible | Possible | Possible | Possible | No (`40P01` deadlocks still possible) |
| `REPEATABLE READ` | Impossible | Impossible | Impossible (in PG!) | **Possible** | **Yes** (on concurrent row update) |
| `SERIALIZABLE` (SSI) | Impossible | Impossible | Impossible | **Impossible** | **Yes** (on rw-dependency cycles) |

*(PostgreSQL maps `READ UNCOMMITTED` to `READ COMMITTED`—dirty reads never exist in PostgreSQL.)*

### `READ COMMITTED` Subtleties
- **Statement-level snapshot:** Two `SELECT`s in the same transaction can see different committed data.
- **EvalPlanQual (EPQ) re-evaluation:** If `UPDATE`/`DELETE`/`SELECT FOR UPDATE` hits a row currently locked by another transaction, it waits. Once the first transaction commits, PostgreSQL **re-evaluates the `WHERE` clause** against the newly committed row version (skipping it if it no longer matches, or updating the new version if it still matches).
- **Lost-update hazard:** Reading a balance in app code, computing `balance - 50`, and issuing `UPDATE accounts SET balance = $new WHERE id = $id` silently overwrites concurrent changes! Fix with atomic SQL (`SET balance = balance - 50 WHERE balance >= 50`), `SELECT ... FOR NO KEY UPDATE`, optimistic versioning (`WHERE version = $v`), or `REPEATABLE READ`/`SERIALIZABLE`.

### `REPEATABLE READ` & Write Skew
- Takes **one snapshot** at the first non-transaction-control statement of the transaction.
- If a transaction attempts to `UPDATE`/`DELETE`/`FOR UPDATE` a row already modified by a concurrent transaction committed after its snapshot, PostgreSQL immediately aborts with `ERROR: could not serialize access due to concurrent update` (`SQLSTATE 40001`).
- **Write skew example (why `REPEATABLE READ` is not enough for multi-row invariants):** Two doctors are on call (`count(*) >= 1` required). Tx A and Tx B both check `count(*) = 2` in their snapshots, and each updates *their own* row to `on_call = false`. Because they modify disjoint rows, `REPEATABLE READ` allows both to commit—leaving 0 doctors on call!

### `SERIALIZABLE` (Serializable Snapshot Isolation — SSI)
- Tracks **predicate locks** (`SIReadLock`) on accessed index ranges/pages/tables (without blocking readers or writers!) and aborts one transaction with `SQLSTATE 40001` whenever a dangerous rw-antidependency cycle forms.
- **Tuning & caveats:**
  - Keep `SERIALIZABLE` transactions short and indexed (table scans escalate `SIReadLock` to relation-level, increasing false-positive `40001` aborts).
  - Always use `BEGIN TRANSACTION ISOLATION LEVEL SERIALIZABLE READ ONLY DEFERRABLE;` for long analytical reports to guarantee a safe snapshot with zero aborts.
  - Raise `max_pred_locks_per_transaction` if heavy SSI workloads log predicate-lock memory warnings.

## 3. Mandatory Retry Policy

Every application using `REPEATABLE READ`, `SERIALIZABLE`, or multi-row locking should wrap transactional units of work in a bounded exponential-backoff-with-jitter retry loop on:
- **`40001`** (`serialization_failure`)
- **`40P01`** (`deadlock_detected`)

Ensure the retried block is idempotent with respect to external side effects (never call external payment/email APIs inside a retryable DB transaction!).

## 4. Transaction IDs & Subtransaction Hazards (Ch. 67)

- PostgreSQL uses 32-bit transaction IDs (`xid`); read-only transactions do **not** consume an XID (they get a cheap virtual XID).
- **Subtransactions (`SAVEPOINT`, PL/pgSQL `BEGIN ... EXCEPTION`):** Each subtransaction consumes a real XID once it writes. Each backend caches at most **64** active subtransaction XIDs in `PGPROC`; exceeding 64 overflows into `pg_subtrans`, causing severe `SubtransSLRU` contention across all sessions. Never put `SAVEPOINT` or `EXCEPTION` blocks inside large loops—use `INSERT ... ON CONFLICT` instead!
- **PG 19 `postgres_fdw` propagation:** Transactions now pass `READ ONLY` and `DEFERRABLE` status to `postgres_fdw` remote sessions (so `READ ONLY` transactions can no longer write via `postgres_fdw`).
