# Row, Statement, Constraint & Transition-Table Triggers

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 37 Triggers* and *Ch. 41.10 Trigger Functions*).

## 1. Trigger Timing & Granularity Matrix

| Trigger Type | Can Modify `NEW`? | Can Cancel Row Op? | Typical Use Case |
|---|---|---|---|
| `BEFORE ... FOR EACH ROW` | **Yes** (`RETURN NEW`) | **Yes** (`RETURN NULL`) | Normalize input, stamp `updated_at`, lightweight validation |
| `AFTER ... FOR EACH ROW` | No (return ignored) | No (must `RAISE EXCEPTION`) | Cross-table side effects, audit rows, `pg_notify` |
| `AFTER ... FOR EACH STATEMENT` (+ transition tables) | No | No (must `RAISE EXCEPTION`) | **Bulk audit logs**, materialized summary maintenance (fastest for multi-row DML!) |
| `INSTEAD OF ... FOR EACH ROW` (views only) | N/A | N/A | Make complex multi-table views updatable |
| `CONSTRAINT TRIGGER` (`AFTER ROW`, `DEFERRABLE`) | No | No (must `RAISE EXCEPTION`) | Cross-table invariants validated at `COMMIT` |

## 2. High-Performance Patterns

### Skip Unnecessary Firings with `WHEN`
```sql
CREATE OR REPLACE FUNCTION app.set_updated_at()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.updated_at := now();
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_orders_updated_at
    BEFORE UPDATE ON app.orders
    FOR EACH ROW
    WHEN (OLD.* IS DISTINCT FROM NEW.*)
    EXECUTE FUNCTION app.set_updated_at();
```

### Bulk Auditing with Transition Tables (`REFERENCING NEW TABLE`)
For a `10,000`-row `UPDATE`, a row-level trigger invokes PL/pgSQL `10,000` times; a statement-level trigger with transition tables runs **once**:

```sql
CREATE OR REPLACE FUNCTION app.audit_price_changes()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO app.price_audit (product_id, old_price, new_price, changed_at)
    SELECT o.id, o.price_cents, n.price_cents, now()
    FROM old_rows o
    JOIN new_rows n ON n.id = o.id
    WHERE o.price_cents IS DISTINCT FROM n.price_cents;
    RETURN NULL;
END;
$$;

CREATE TRIGGER trg_products_price_audit
    AFTER UPDATE ON app.products
    REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows
    FOR EACH STATEMENT
    EXECUTE FUNCTION app.audit_price_changes();
```

### Preventing Infinite Trigger Recursion
If a trigger on table `A` updates table `A` (or `A -> B -> A`), guard against runaway recursion using `pg_trigger_depth()`:
```sql
IF pg_trigger_depth() > 1 THEN
    RETURN NEW;
END IF;
```

## 3. Subtle Trigger Caveats
- **Execution order:** Multiple triggers of the same timing/event fire in **alphabetical order by trigger name**.
- **Partitioned tables:** Triggers defined on a partitioned parent automatically propagate to all existing and newly attached partitions.
- **Logical replication:** By default, triggers on a subscriber table do **not** fire for replicated changes (`ENABLE TRIGGER` = origin only). Use `ALTER TABLE t ENABLE ALWAYS TRIGGER trg_name` (or `ENABLE REPLICA TRIGGER`) if a subscriber trigger must run on replicated rows.
- **`BEFORE` triggers vs. `RETURNING`:** Modifications made to `NEW` in a `BEFORE` trigger are visible in the statement's `RETURNING` output and in `AFTER` triggers.
