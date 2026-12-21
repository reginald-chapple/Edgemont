# Live Activity, Lock Trees & PG 19 Wait Events

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 27.2 Viewing Statistics*, *Ch. 53 System Views*, and *Appendix E.1 Release 19*).

## 1. Finding the Root Blocker (Lock-Tree Query)

When queries pile up on `wait_event_type = 'Lock'`, find the **unblocked head-of-line blocker** (which is often `idle in transaction`!):

```sql
WITH blocked AS (
    SELECT pid, pg_blocking_pids(pid) AS blockers
    FROM pg_stat_activity
    WHERE cardinality(pg_blocking_pids(pid)) > 0
)
SELECT a.pid AS root_blocker_pid,
       a.usename,
       a.application_name,
       a.state,
       now() - a.xact_start AS xact_age,
       now() - a.state_change AS state_age,
       a.wait_event_type,
       a.wait_event,
       left(a.query, 120) AS last_query,
       count(b.pid) AS directly_blocked_count
FROM pg_stat_activity a
JOIN blocked b ON a.pid = ANY(b.blockers)
WHERE cardinality(pg_blocking_pids(a.pid)) = 0
GROUP BY a.pid, a.usename, a.application_name, a.state,
         a.xact_start, a.state_change, a.wait_event_type, a.wait_event, a.query
ORDER BY directly_blocked_count DESC;
```

- **Inspecting held vs. awaited relation locks:**
  ```sql
  SELECT l.pid, l.relation::regclass, l.locktype, l.mode, l.granted,
         a.state, left(a.query, 80)
  FROM pg_locks l
  JOIN pg_stat_activity a ON a.pid = l.pid
  WHERE NOT l.granted OR l.relation IS NOT NULL
  ORDER BY l.granted, l.pid;
  ```
- **Row-level lock inspection (`pgrowlocks`):** Use `SELECT * FROM pgrowlocks('app.orders');` (contrib) when diagnosing hot-row contention on a specific table.

## 2. Wait Event Triage & PostgreSQL 19 Renames

| `wait_event_type` | Common `wait_event`s | Meaning & First Action |
|---|---|---|
| *(NULL)* | *(NULL)* | Actively burning CPU (large sort, hash, JSON/regex, sequential scan in cache) |
| `Lock` | `relation`, `transactionid`, `tuple`, `extend` | Heavyweight DDL/DML lock wait -> check `pg_blocking_pids(pid)` |
| `LWLock` | **`BufferShared`**, **`BufferShareExclusive`**, **`BufferExclusive`** *(PG 19)*, `LockManager`, `WALInsert`, `SubtransSLRU` | Internal shared-memory contention (`SubtransSLRU` = subtransaction overflow; `LockManager` = huge partition/index count per query) |
| **`BUFFER`** *(PG 19)* | **`BufferCleanup`** *(PG 19)* | Waiting for a buffer pin (e.g., `VACUUM` waiting on a concurrent scan pinning a page) |
| `IO` | `DataFileRead`, `WALWrite`, `WALSync`, `CopyFileRead`/`Write` *(PG 19)* | Disk/storage I/O latency or `shared_buffers` misses |
| `IPC` | `ExecuteGather`, `ParallelFinish`, `BgWorkerStartup` | Waiting on parallel workers or background processes |
| `Client` | `ClientRead`, `ClientWrite` | Waiting on app network I/O (not PostgreSQL's fault!) |

- **PG 19 breaking dashboard changes:**
  - `BUFFERPIN` -> `BUFFER`; `BufferPin` -> `BufferCleanup`.
  - `BufferContent` removed and split into `BufferShared`, `BufferShareExclusive`, and `BufferExclusive` for much sharper buffer-lock diagnosis.
  - Added `COPY` pipe/file/program `IO` wait events and `commit_delay` / WAL write & flush LSN wait events.

## 3. Safe Cancellation vs. Termination

```sql
-- 1. Cancel ONLY the currently running statement (connection stays open)
SELECT pg_cancel_backend(12345);

-- 2. Terminate the entire backend session (rolls back open transaction; use for stuck idle-in-transaction!)
SELECT pg_terminate_backend(12345);
```
Grant `pg_signal_backend` to on-call/ops roles so they can terminate stuck non-superuser sessions without holding `SUPERUSER`.
