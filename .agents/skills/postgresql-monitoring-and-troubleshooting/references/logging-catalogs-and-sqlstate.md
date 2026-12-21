# Structured Logging, Catalog Introspection & `SQLSTATE` Error Triage

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 19.8 Error Reporting and Logging*, *Ch. 52–53 System Catalogs*, *Appendix A PostgreSQL Error Codes*, and *Appendix E.1 Release 19*).

## 1. Production Logging Baseline (PostgreSQL 19)

```ini
# postgresql.conf
logging_collector = on
log_destination = 'jsonlog'             # machine-parseable JSON logs (or 'csvlog' / 'stderr')
log_min_duration_statement = '500ms'    # log slow queries (use log_min_duration_sample + sample_rate on high-QPS)
log_checkpoints = on
log_connections = on                    # or selective options
log_disconnections = on
log_lock_waits = on                     # PG 19 default is now ON!
deadlock_timeout = '1s'
log_temp_files = '10MB'                 # catch queries spilling to disk
log_autovacuum_min_duration = '1s'      # PG 19: vacuums only
log_autoanalyze_min_duration = '1s'     # PG 19: separate GUC for slow auto-analyzes!
log_min_messages = 'warning'            # PG 19 supports per-process type:level, e.g. 'autovacuum:info, warning'
```

- **PG 19 per-process `log_min_messages`:** Target verbose diagnostics at a single subsystem without flooding logs—for example, `log_min_messages = 'checkpointer:debug1, autovacuum:info, warning'`.
- **PG 19 remote log format consistency:** Messages arriving from remote servers (logical replication, `postgres_fdw`, `dblink`) now log in the same format as local server messages.

## 2. Essential `pg_catalog` Introspection Snippets

```sql
-- Top 15 largest relations (table + indexes + TOAST)
SELECT c.oid::regclass AS relation,
       pg_size_pretty(pg_total_relation_size(c.oid)) AS total_size,
       pg_size_pretty(pg_relation_size(c.oid)) AS table_size,
       pg_size_pretty(pg_indexes_size(c.oid)) AS index_size
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind IN ('r', 'm') AND n.nspname NOT IN ('pg_catalog', 'information_schema')
ORDER BY pg_total_relation_size(c.oid) DESC
LIMIT 15;
```

## 3. `SQLSTATE` Error Code Classification (Appendix A)

Always branch on the 5-character **`SQLSTATE` code** (never regex-match human error message text, which varies by locale and PostgreSQL version!).

| `SQLSTATE` | Condition Name | Category | Application Handling |
|---|---|---|---|
| **`40001`** | `serialization_failure` | Transaction conflict | **Retry entire transaction** with jittered backoff |
| **`40P01`** | `deadlock_detected` | Transaction conflict | **Retry entire transaction** with jittered backoff + fix lock order |
| **`55P03`** | `lock_not_available` | `NOWAIT` / `lock_timeout` | Retry or return 409/503 depending on UX |
| **`57014`** | `query_canceled` | `statement_timeout` / `pg_cancel_backend` | Do not blindly retry heavy query; investigate plan |
| **`23505`** | `unique_violation` | Integrity constraint | Map to domain conflict (409) or use `ON CONFLICT` |
| **`23503`** | `foreign_key_violation` | Integrity constraint | Map to missing reference (400/404/409) |
| **`23502`** | `not_null_violation` | Integrity constraint | Map to validation error (400) |
| **`23514`** | `check_violation` | Integrity constraint | Map to validation error (400) |
| **`23P01`** | `exclusion_violation` | `EXCLUDE` / temporal overlap | Map to scheduling/overlap conflict (409) |
| **`22P02`** | `invalid_text_representation` | Bad input cast (e.g., bad UUID/int) | Map to validation error (400) |
| **`08000`–`08006`** | Connection exception | Network/socket drop | Reconnect pool; retry **only** if operation is idempotent |
| **`53300`** | `too_many_connections` | Resource exhaustion | Backoff + check pooler limits |
| **`57P01`–`57P03`** | Shutdown / crash / recovery | Server restart/failover | Reconnect with backoff; retry idempotent ops |
| **`XX000`–`XX002`** | Internal / data corrupted / index corrupted | Fatal server error | Page on-call immediately; run `amcheck` |
