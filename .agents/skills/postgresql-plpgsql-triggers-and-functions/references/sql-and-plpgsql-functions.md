# SQL & PL/pgSQL Functions, Procedures, Dynamic SQL & `EXCEPTION` Hazards

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 36 Extending SQL* and *Ch. 41 PL/pgSQL*).

## 1. `LANGUAGE sql` Inlining vs. `LANGUAGE plpgsql`

```sql
-- Inlinable SQL function (planner merges body directly into caller's query!)
CREATE OR REPLACE FUNCTION app.cents_to_dollars(p_cents bigint)
RETURNS numeric
LANGUAGE sql
IMMUTABLE STRICT PARALLEL SAFE
RETURN p_cents / 100.0;
```
- **SQL-standard `RETURN expr` / `BEGIN ATOMIC ... END`:** Parses and validates dependencies at `CREATE FUNCTION` time (prevents silent breakage when referenced columns are renamed or dropped!).
- **When inlining happens:** Only for `LANGUAGE sql` functions without `SECURITY DEFINER`, `SET` GUC clauses, or `STRICT` mismatch on volatile arguments.
- **When to use `LANGUAGE plpgsql`:** Multi-step procedural logic, branching (`IF`/`CASE`), dynamic SQL (`EXECUTE`), cursor iteration, or `GET DIAGNOSTICS`.

## 2. Volatility & Parallel Safety

| Marking | Meaning | Index / Generated Col? | Planner Caching |
|---|---|---|---|
| `IMMUTABLE` | Pure function of arguments only | Yes (expression indexes & generated cols) | Evaluated once at plan time for constants |
| `STABLE` | Read-only; stable within one statement | No (but usable in index **scan** conditions!) | Allowed in Index Scan quals (`WHERE created_at >= now() - '1d'::interval`) |
| `VOLATILE` *(default)* | Side effects or varies per call | No | Re-evaluated on **every row**! |

- Always add **`PARALLEL SAFE`** to read-only functions that don't access temp tables, sequences, or modify session state—otherwise calling them forces a single-threaded plan!
- **PG 19 helper `error_on_null(anyelement)`:** Returns its argument unchanged or raises an error if `NULL`—concise runtime assertion inside SQL/PL/pgSQL expressions.

## 3. Dynamic SQL Without SQL Injection

```sql
-- SAFE: identifiers via %I (or regclass), values via USING $1/$2
EXECUTE format(
    'UPDATE %I.%I SET %I = $1 WHERE id = $2',
    p_schema, p_table, p_col
) USING p_new_val, p_id;
```
- Never interpolate user values with `||` or `%s`!
- Use `FOUND` or `GET DIAGNOSTICS v_rows = ROW_COUNT;` to verify affected row counts after `INSERT`/`UPDATE`/`DELETE`/`EXECUTE`.
- Use `PERFORM func(...);` to discard the result of a `SELECT` inside PL/pgSQL.

## 4. `PROCEDURE`s & Batch Transaction Control

```sql
CREATE OR REPLACE PROCEDURE app.backfill_status(p_batch int DEFAULT 5000)
LANGUAGE plpgsql AS $$
DECLARE
    v_updated int;
BEGIN
    LOOP
        UPDATE app.orders SET status = 'archived'
        WHERE id IN (
            SELECT id FROM app.orders
            WHERE status = 'legacy' LIMIT p_batch
        );
        GET DIAGNOSTICS v_updated = ROW_COUNT;
        COMMIT;  -- Releases locks & allows VACUUM between batches!
        EXIT WHEN v_updated < p_batch;
    END LOOP;
END;
$$;
```
- `COMMIT`/`ROLLBACK` inside a procedure is only allowed when invoked via top-level `CALL` outside an explicit `BEGIN ... COMMIT` block (and not inside a `BEGIN ... EXCEPTION` block).

## 5. The `EXCEPTION` Subtransaction Trap

Every PL/pgSQL `BEGIN ... EXCEPTION WHEN ... THEN ... END;` block allocates a **subtransaction**.
- If a transaction writes data and enters >64 nested or concurrent subtransactions, `PGPROC`'s 64-entry subxid cache overflows into `pg_subtrans`, causing global `SubtransSLRU` lock contention across every backend.
- **Anti-pattern:** Calling a PL/pgSQL `INSERT ... EXCEPTION WHEN unique_violation THEN UPDATE ...` inside a loop.
- **Correct pattern:** Use native `INSERT ... ON CONFLICT DO UPDATE` / PG 19 `ON CONFLICT DO SELECT`!
