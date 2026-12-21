# Database Roles, Privileges, Predefined Roles & `SECURITY DEFINER`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5.9 Privileges*, *Ch. 21 Database Roles*, and *Appendix E.1 Release 19*).

## 1. Least-Privilege Role Architecture

Separate roles into three tiers—never share one `SUPERUSER` or owner role across migrations, application traffic, and analytics:

```sql
-- 1. Non-login group roles
CREATE ROLE app_migrator NOLOGIN;
CREATE ROLE app_rw       NOLOGIN;
CREATE ROLE app_ro       NOLOGIN;

-- 2. Schema owned by migrator (not postgres, not app_rw)
CREATE SCHEMA app AUTHORIZATION app_migrator;

-- 3. Default privileges so future tables created by app_migrator are auto-accessible
ALTER DEFAULT PRIVILEGES FOR ROLE app_migrator IN SCHEMA app
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO app_rw;
ALTER DEFAULT PRIVILEGES FOR ROLE app_migrator IN SCHEMA app
    GRANT USAGE, SELECT ON SEQUENCES TO app_rw;
ALTER DEFAULT PRIVILEGES FOR ROLE app_migrator IN SCHEMA app
    GRANT SELECT ON TABLES TO app_ro;

-- 4. Individual login roles inherit from group roles
CREATE ROLE svc_api LOGIN PASSWORD '...' IN ROLE app_rw;
CREATE ROLE bi_reader LOGIN PASSWORD '...' IN ROLE app_ro;
```

- **Remember `ALTER DEFAULT PRIVILEGES` only affects future objects** created by the specified `FOR ROLE` creator—it does not retroactively grant on existing tables!
- **Schema `USAGE` is required:** Granting `SELECT ON TABLE app.orders` does nothing unless the role also has `GRANT USAGE ON SCHEMA app`.
- **PG 19 identifier rule:** Role, database, and tablespace names cannot contain carriage returns (`\r`) or line feeds (`\n`).

## 2. Role Membership Options & PG 19 `GRANTED BY`

When granting role membership (`GRANT group_role TO member_role WITH ...`):
- `INHERIT TRUE/FALSE`: Whether `member_role` automatically receives `group_role`'s privileges without executing `SET ROLE group_role`.
- `SET TRUE/FALSE`: Whether `member_role` can execute `SET ROLE group_role`.
- `ADMIN TRUE/FALSE`: Whether `member_role` can grant/revoke `group_role` to others.
- **PG 19 `GRANT`/`REVOKE ... GRANTED BY role_name`:** Allows specifying the exact grantor role recorded in ACLs when a user belongs to multiple administrative roles, avoiding ambiguous privilege chains during later `REVOKE`.

## 3. Predefined Roles (Avoid `SUPERUSER`!)

| Predefined Role | Purpose |
|---|---|
| `pg_read_all_data` | Read all tables/views/sequences (bypasses RLS—use only for backups/auditors!) |
| `pg_write_all_data` | Write all tables/views/sequences (cannot run DDL) |
| `pg_monitor` | Combines `pg_read_all_settings`, `pg_read_all_stats`, `pg_stat_scan_tables`—ideal for Prometheus/Datadog agents |
| `pg_signal_backend` | Cancel queries (`pg_cancel_backend`) or terminate non-superuser backends (`pg_terminate_backend`) |
| `pg_checkpoint` | Execute `CHECKPOINT` |
| `pg_maintain` | Run `VACUUM`, `ANALYZE`, `REINDEX`, `REFRESH MATERIALIZED VIEW`, `REPACK` on tables |
| `pg_create_subscription` | Create logical replication subscriptions |
| `pg_read_server_files` / `pg_execute_server_program` | Dangerous! Equivalent to OS-level `postgres` user access—grant rarely or never |

## 4. Hardening `SECURITY DEFINER` Functions (Ch. 21.6)

A `SECURITY DEFINER` function runs with the privileges of its **owner**, not the caller. Without an explicit `search_path`, a malicious caller can create a trojan operator or function in `pg_temp` (or a writable schema) and hijack execution!

```sql
CREATE OR REPLACE FUNCTION app.reset_user_mfa(p_user_id bigint)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, app, pg_temp  -- pg_temp MUST be last!
AS $$
BEGIN
    UPDATE app.users SET mfa_secret = NULL WHERE id = p_user_id;
END;
$$;

-- Restrict execution explicitly (PostgreSQL grants EXECUTE to PUBLIC by default!)
REVOKE ALL ON FUNCTION app.reset_user_mfa(bigint) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.reset_user_mfa(bigint) TO app_admin;
```
- **Always put `pg_temp` last** (or omit it and schema-qualify every object)—if omitted, PostgreSQL implicitly searches `pg_temp` *first* for non-operator objects!
- **Always `REVOKE EXECUTE ... FROM PUBLIC`** on privileged `SECURITY DEFINER` functions immediately after creation.
