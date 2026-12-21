# PostgreSQL 19.0 Flagship Features Quick Index

Reference distilled from **PostgreSQL 19.0 Documentation** (*Appendix E.1 Release 19*).

| Area | PostgreSQL 19.0 Feature | Deep-Dive Skill |
|---|---|---|
| **Online Maintenance** | `REPACK (CONCURRENTLY)` unifying `VACUUM FULL` + `CLUSTER` without blocking reads/writes; `pg_stat_progress_repack` | `postgresql-server-configuration-and-maintenance` |
| **Plan Stabilization** | `pg_plan_advice` (`EXPLAIN (PLAN_ADVICE)`) & `pg_stash_advice` (DSM + disk-persisted advice by `query_id`) | `postgresql-query-planning-and-performance` |
| **Standby Consistency** | `WAIT FOR LSN 'lsn' WITH (MODE 'standby_replay', TIMEOUT '...', NO_THROW)` for read-your-writes on standbys | `postgresql-concurrency-and-mvcc`, `postgresql-backup-recovery-and-ha` |
| **Upserts & SQL** | `INSERT ... ON CONFLICT DO SELECT [FOR UPDATE/SHARE] RETURNING`; window `IGNORE NULLS` / `RESPECT NULLS`; `NOT IN` -> `ANTI JOIN` | `postgresql-queries-and-dml` |
| **Bulk `COPY`** | `COPY TO ... (FORMAT json, FORCE_ARRAY)`, `COPY FROM ... (ON_ERROR set_null, HEADER N)`, direct partitioned `COPY TO` | `postgresql-queries-and-dml` |
| **DDL & Constraints** | `ALTER TABLE ... ALTER CONSTRAINT ... [NOT] ENFORCED` on `CHECK`; virtual generated col `SET EXPRESSION` with `CHECK`; `CREATE SCHEMA` forward FKs | `postgresql-schema-and-ddl` |
| **Data Types & JSON** | `uuid <-> bytea` casts; `base64url` & `base32hex`; `oid8` & `regdatabase`; `jsonpath` string methods (`.lower()`, `.btrim()`, `.split_part()`, etc.); `range_minus_multi()` | `postgresql-data-types-and-json` |
| **Logical Replication** | Online logical activation from `wal_level = replica` (`effective_wal_level`); logical replication of **sequences**; `retain_dead_tuples`/`update_deleted`; per-sub `wal_receiver_timeout` | `postgresql-logical-replication-and-cdc` |
| **Autovacuum & I/O** | Parallel index autovacuum; autovacuum prioritization score weights; automatic I/O worker scaling; 100M wraparound warning; `CHECKPOINT (MODE, FLUSH_UNLOGGED)` | `postgresql-server-configuration-and-maintenance` |
| **Observability** | `EXPLAIN (ANALYZE, IO)` & WAL FPI bytes & `Memoize` estimates; `pg_overexplain`; per-process `log_min_messages` (`type:level`); `pg_get_multixact_stats()`; `pg_stat_wal` FPI bytes | `postgresql-monitoring-and-troubleshooting`, `postgresql-query-planning-and-performance` |
| **Security & TLS** | Server-side SNI (`pg_hosts.conf`); `GRANT`/`REVOKE ... GRANTED BY`; `pg_read_all_data` large-object dumps; OAuth custom HBA options & `oauth_ca_file` | `postgresql-security-and-auth`, `postgresql-libpq-and-wire-protocol` |
| **Extensions & Perf** | AVX2 page checksums & ARM CRC32C & SIMD hex; Unicode 17.0; `ShmemRequestStruct()`; planner hooks; PL/Python event triggers; `CREATE AGGREGATE ... SUPPORT` | `postgresql-fdw-and-extensions`, `postgresql-plpgsql-triggers-and-functions` |
