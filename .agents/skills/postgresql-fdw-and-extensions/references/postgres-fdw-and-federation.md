# `postgres_fdw`, Pushdown Tuning, `file_fdw` & `dblink`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5.14 Foreign Data*, *Appendix F.11 `dblink`*, *F.15 `file_fdw`*, *F.40 `postgres_fdw`*, and *Appendix E.1 Release 19*).

## 1. Setting Up `postgres_fdw` Cleanly

```sql
CREATE EXTENSION IF NOT EXISTS postgres_fdw;

CREATE SERVER analytics_srv
    FOREIGN DATA WRAPPER postgres_fdw
    OPTIONS (
        host 'analytics.internal',
        port '5432',
        dbname 'analytics',
        sslmode 'verify-full',
        fetch_size '2000',
        batch_size '200',
        async_capable 'true',
        use_remote_estimate 'false'
    );

CREATE USER MAPPING FOR app_rw
    SERVER analytics_srv
    OPTIONS (user 'fdw_reader', password '...');

IMPORT FOREIGN SCHEMA public
    LIMIT TO (orders, customers)
    FROM SERVER analytics_srv
    INTO remote_analytics;
```

## 2. Controlling Pushdown & Performance

- **What `postgres_fdw` pushes down automatically:**
  - `WHERE` clauses using built-in immutable functions/operators (plus functions from extensions explicitly listed in `OPTIONS (extensions 'pg_trgm, unaccent')`).
  - Inner/outer `JOIN`s between foreign tables on the **same server and user mapping**.
  - `ORDER BY`, `LIMIT`/`OFFSET`, and standard aggregates (`count`, `sum`, `avg`, `min`, `max`).
  - Direct `UPDATE`/`DELETE` (when filters push down cleanly).
- **`use_remote_estimate`:** When `false` (default), the local planner uses local `ANALYZE` stats (run `ANALYZE remote_analytics.orders;` periodically!). Setting `true` sends a remote `EXPLAIN` during every local planning call—accurate for skewed ad-hoc queries, but adds a full network RTT to planning time!
- **Parallel shard queries (`async_capable = 'true'`):** When a partitioned table has multiple foreign partitions on distinct remote servers, PostgreSQL issues `Foreign Scan`s asynchronously in parallel!
- **Connection reuse & cleanup:** `postgres_fdw` caches remote connections per backend; set `keep_connections = 'off'` or call `postgres_fdw_disconnect_all()` if idle remote connections accumulate.
- **PG 19 transaction-mode propagation:** `READ ONLY` and `DEFERRABLE` transaction attributes now propagate to `postgres_fdw` remote sessions, preventing accidental remote writes inside local `READ ONLY` transactions.
- **PG 19 `CREATE FOREIGN DATA WRAPPER ... CONNECTION`:** Allows FDWs to specify a connection-parameter callback function usable by `CREATE SUBSCRIPTION ... SERVER`.

## 3. `file_fdw` vs. `dblink`

- **`file_fdw`:** Exposes local server CSV/text files or program stdout as read-only SQL tables (uses `COPY` parser). Requires `SUPERUSER` or `pg_read_server_files` / `pg_execute_server_program`.
- **`dblink`:** Legacy procedural remote-SQL wrapper. Avoid for standard queries (no pushdown, manual column typing); its only remaining niche is issuing **autonomous transactions** (e.g., logging an audit record that commits even if the outer local transaction rolls back).
