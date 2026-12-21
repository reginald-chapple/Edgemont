# Event Triggers, Transactional `LISTEN`/`NOTIFY` & `tablefunc`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 38 Event Triggers*, *Part VI `LISTEN`/`NOTIFY`*, and *Appendix F `tcn`/`tablefunc`*).

## 1. Event Triggers (Database-Wide DDL Auditing & Policy)

Event triggers fire on DDL events across the current database (must be created by a `SUPERUSER`):

| Event | When It Fires | Primary Introspection Function |
|---|---|---|
| `ddl_command_start` | Before a DDL statement executes | `TG_TAG` (e.g., `'DROP TABLE'`, `'ALTER TABLE'`) |
| `ddl_command_end` | After DDL completes (before commit) | `pg_event_trigger_ddl_commands()` |
| `sql_drop` | After objects are dropped | `pg_event_trigger_dropped_objects()` |
| `table_rewrite` | Right before `ALTER TABLE` triggers a full table rewrite! | `pg_event_trigger_table_rewrite_oid()` / `_reason()` |

```sql
-- Guardrail: block accidental full table rewrites in production migrations
CREATE OR REPLACE FUNCTION admin.block_table_rewrites()
RETURNS event_trigger LANGUAGE plpgsql AS $$
BEGIN
    IF current_setting('app.allow_table_rewrite', true) IS DISTINCT FROM 'on' THEN
        RAISE EXCEPTION 'Table rewrite blocked on % (set app.allow_table_rewrite = on to override)',
            pg_event_trigger_table_rewrite_oid()::regclass;
    END IF;
END;
$$;

CREATE EVENT TRIGGER etrg_block_rewrites
    ON table_rewrite
    EXECUTE FUNCTION admin.block_table_rewrites();
```
- **PG 19 enhancement:** Event triggers can now also be written in **PL/Python** (in addition to PL/pgSQL, PL/Tcl, PL/Perl, and C).

## 2. Transactional `LISTEN` / `NOTIFY`

```sql
-- Listener session:
LISTEN order_events;

-- Publisher transaction (prefer pg_notify() for parameterized payloads):
SELECT pg_notify('order_events', json_build_object('order_id', NEW.id, 'event', 'paid')::text);
```

### Critical Semantics & Limits
1. **Strictly transactional:** Notifications are queued and delivered **only if the sending transaction commits** (discarded on `ROLLBACK`).
2. **8,000-byte payload limit:** Keep payloads tiny (just an ID + event type; consumers fetch full state from the database or outbox table).
3. **Deduplication:** Identical `(channel, payload)` pairs sent multiple times within the same transaction are collapsed into a single notification.
4. **Ephemeral (at-most-once):** If no listener is connected when `NOTIFY` commits, the message is lost! For durable event delivery, write to an **outbox table** and use `pg_notify` strictly as a low-latency wakeup signal.
5. **Queue limit & lock contention:** Notifications are stored in a finite shared queue (`pg_notify` SLRU) and acquire a global lock at commit—do not use `NOTIFY` as a high-throughput message broker (>thousands of distinct notifications/sec).

## 3. Useful Supplied Modules (`tcn`, `tablefunc`)

- **`tcn` (Triggered Change Notification, Appendix F.46):** Ready-made C trigger (`triggered_change_notification`) that emits `NOTIFY tcn` with table name, operation (`I`/`U`/`D`), and primary key values.
- **`tablefunc` (`crosstab`, Appendix F.45):** Pivots row-oriented key/value query results into columns (`crosstab(source_sql, category_sql)`), plus `connectby()` for legacy hierarchies (prefer `WITH RECURSIVE` for new code).
