# DML, `ON CONFLICT DO SELECT`, `MERGE`, `RETURNING` & `COPY`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 6 Data Manipulation* and *Part VI `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `COPY`*).

## 1. `INSERT ... ON CONFLICT` (Including PG 19 `DO SELECT`)

PostgreSQL's `ON CONFLICT` resolves unique-index or exclusion-constraint conflicts atomically without rolling back the statement or burning subtransaction XIDs.

### Conflict Actions
1. **`DO NOTHING`:** Silently skips conflicting rows. Does **not** return skipped rows in `RETURNING`.
2. **`DO SELECT [ FOR UPDATE | NO KEY UPDATE | SHARE | KEY SHARE ] [ WHERE condition ]` (New in PG 19):**
   - Returns the existing conflicting row via `RETURNING` **without** rewriting the tuple, generating unnecessary WAL/dead tuples, or firing `UPDATE` triggers!
   - Optionally locks the conflicting row (`FOR UPDATE`, `FOR NO KEY UPDATE`, `FOR SHARE`, `FOR KEY SHARE`) so subsequent statements in the same transaction can safely reference or modify it.
   ```sql
   -- Race-free idempotent get-or-create
   INSERT INTO customers (email, display_name)
   VALUES ($1, $2)
   ON CONFLICT (email) DO SELECT FOR KEY SHARE
   RETURNING id, email, (old.id IS NULL) AS created;
   ```
   - `WHERE condition` filters which conflicting rows are returned (can reference both the existing row and `EXCLUDED.*`).
3. **`DO UPDATE SET ... [ WHERE condition ]`:**
   - Updates the conflicting row using `EXCLUDED.col` for the proposed values.
   - Always include an explicit `WHERE` guard if you want to skip no-op writes (e.g., `WHERE target.updated_at < EXCLUDED.updated_at`).
   - **Batch trap:** An `INSERT ... ON CONFLICT DO UPDATE` statement cannot affect the same conflicting row twice within a single command (`ERROR: ON CONFLICT DO UPDATE command cannot affect row a second time`). Deduplicate the input batch first.
   - **Constraint arbiter rule:** Deferrable `UNIQUE` constraints cannot be used as `ON CONFLICT` arbiters. Partial unique indexes require repeating the exact `WHERE` predicate in `ON CONFLICT (cols) WHERE predicate`.

## 2. `RETURNING` with `OLD` and `NEW` Aliases

`INSERT`, `UPDATE`, `DELETE`, and `MERGE` all support `RETURNING` with explicit `old.*` and `new.*` row images:

```sql
UPDATE inventory
SET quantity = quantity - $2
WHERE sku = $1 AND quantity >= $2
RETURNING sku,
          old.quantity AS prev_qty,
          new.quantity AS next_qty,
          new.quantity - old.quantity AS delta;
```

- **Name collision escape hatch:** If your table has a column literally named `old` or `new`, rename the pseudo-aliases:
  ```sql
  UPDATE audit_pairs SET old = $1, new = $2
  WHERE id = $3
  RETURNING WITH (OLD AS before_row, NEW AS after_row)
      before_row.new AS prev_new, after_row.new AS curr_new;
  ```
- **Defaults:** `old.*` is `NULL` for newly inserted rows; `new.*` is `NULL` for deleted rows. In `ON CONFLICT DO SELECT` / `DO UPDATE`, `old.*` is non-NULL for conflicting rows (making `old.id IS NULL` a clean way to distinguish inserted vs. pre-existing rows).
- **Triggers:** `RETURNING` reflects modifications made by `BEFORE` triggers.

## 3. `MERGE`

Use `MERGE` for set-oriented synchronization between a source query/table and a target table:

```sql
MERGE INTO accounts t
USING staging_balances s
ON t.account_id = s.account_id
WHEN MATCHED AND s.closed THEN
    DELETE
WHEN MATCHED THEN
    UPDATE SET balance_cents = s.balance_cents, updated_at = now()
WHEN NOT MATCHED BY TARGET THEN
    INSERT (account_id, balance_cents) VALUES (s.account_id, s.balance_cents)
WHEN NOT MATCHED BY SOURCE AND t.status = 'ephemeral' THEN
    DELETE
RETURNING merge_action(), t.account_id, old.balance_cents, new.balance_cents;
```

- `merge_action()` returns `'INSERT'`, `'UPDATE'`, or `'DELETE'` in `RETURNING`.
- **Concurrency caveat:** Unlike `INSERT ... ON CONFLICT`, `MERGE` under `READ COMMITTED` does **not** atomically protect against a concurrent `INSERT` of the same key—two concurrent `MERGE` calls inserting the same new key can raise a `unique_violation` (`23505`). Use `ON CONFLICT` for high-contention single-key upserts, or run `MERGE` under `SERIALIZABLE` with retry logic.

## 4. Data-Modifying (Writable) CTEs

```sql
WITH moved AS (
    DELETE FROM pending_jobs
    WHERE scheduled_at <= now()
    RETURNING *
)
INSERT INTO archived_jobs
SELECT * FROM moved;
```
- **Snapshot rule:** All sub-statements in a `WITH` query see the **same** database snapshot; a later CTE cannot see rows modified by an earlier CTE except through its `RETURNING` output.
- **Execution guarantee:** Top-level data-modifying CTEs always run to completion even if the outer `SELECT` applies `LIMIT` or doesn't read all rows.

## 5. Bulk `COPY` (PostgreSQL 19 Options)

```sql
-- Resilient CSV ingest: skip 2 header lines, coerce malformed cells to NULL
COPY staging_events (occurred_at, user_id, amount)
FROM STDIN
WITH (
    FORMAT csv,
    HEADER 2,
    ON_ERROR set_null,
    LOG_VERBOSITY verbose
);

-- Export a partitioned table directly as a single JSON array (PG 19)
COPY audit_events TO STDOUT WITH (FORMAT json, FORCE_ARRAY);
```

- **`ON_ERROR` modes:** `stop` (default), `ignore` (skip bad rows), `set_null` (PG 19: replace invalid input values with `NULL` while preserving the rest of the row; subject to `NOT NULL` constraints).
- **`HEADER`:** Accepts boolean or integer line count (`HEADER 3` skips 3 header lines on `COPY FROM`).
- **`COPY TO` on partitioned tables:** Directly supported in PG 19 without wrapping in `COPY (SELECT * FROM partitioned_table) TO ...`.
- **`COPY FROM ... WHERE`:** Filters rows before insertion; PG 19 forbids referencing system columns (`ctid`, `xmin`, etc.) in the `WHERE` clause.
- **Fastest bulk load:** Inside the same transaction that created or `TRUNCATE`d the table, `COPY ... WITH (FREEZE)` (when `wal_level = minimal` or fresh table) minimizes WAL and pre-freezes tuples.
