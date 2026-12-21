---
name: postgresql-19-migration-and-whats-new
description: >-
  Guides upgrading to PostgreSQL 19.0 and adopting PG 19 flagship features:
  breaking changes (standard_conforming_strings always on, btree_gist inet/cidr
  pg_upgrade blocker, json_array() empty-array behavior, max_locks_per_transaction
  default 128, CR/LF identifier ban, MD5 warnings, RADIUS & MULE_INTERNAL removal,
  FTS/pg_trgm locale-provider reindex, wait-event renames), pg_upgrade & logical
  upgrade runbooks, Appendix K hard limits, and a quick index of PG 19 features
  (REPACK CONCURRENTLY, WAIT FOR LSN, pg_plan_advice, ON CONFLICT DO SELECT,
  sequence logical replication). Use when upgrading to or auditing for PG 19.
---

# PostgreSQL 19.0 Migration, Breaking Changes & What's New

Authoritative PostgreSQL 19.0 upgrade checklist, breaking-change catalog, limits table, and feature index distilled from **PostgreSQL 19.0 Documentation** (*Ch. 18.6 Upgrading a PostgreSQL Cluster*, *Appendix E.1 Release 19*, *Appendix K PostgreSQL Limits*, and *Appendix O Obsolete/Renamed Features*).

> **Scope Distinction:** Use **`postgresql-19-migration-and-whats-new`** for planning a PostgreSQL 19 upgrade, checking breaking changes/incompatibilities, verifying hard limits (Appendix K), or discovering PG 19 features. For deep domain usage of any PG 19 feature, load the corresponding domain skill (`postgresql-schema-and-ddl`, `postgresql-queries-and-dml`, `postgresql-data-types-and-json`, `postgresql-concurrency-and-mvcc`, `postgresql-indexing-and-search`, `postgresql-query-planning-and-performance`, `postgresql-security-and-auth`, `postgresql-localization-and-collations`, `postgresql-server-configuration-and-maintenance`, `postgresql-backup-recovery-and-ha`, `postgresql-logical-replication-and-cdc`, `postgresql-monitoring-and-troubleshooting`, `postgresql-plpgsql-triggers-and-functions`, `postgresql-fdw-and-extensions`, `postgresql-libpq-and-wire-protocol`).

## High-Priority PG 19 Upgrade Gates

### 1. Pre-Upgrade Hard Blockers (`pg_upgrade --check`)
- **Drop/recreate `btree_gist` indexes on `inet`/`cidr` columns:** `pg_upgrade` refuses clusters containing `btree_gist` `inet`/`cidr` indexes (PG 19 switches the default to built-in `GiST` `inet_ops`).
- **Audit database, role, and tablespace names for `\r`/`\n`:** `pg_upgrade` rejects identifiers containing carriage returns or line feeds.
- **Remove `radius` from `pg_hba.conf` and migrate `MULE_INTERNAL` databases:** Both were removed in PG 19.
- **Always dump with PG 19 `pg_dump`/`pg_dumpall`:** `standard_conforming_strings` is permanently `on` in PG 19 (`escape_string_warning` removed); legacy dumps with `standard_conforming_strings = off` will fail to load.

### 2. Behavioral & Monitoring Changes to Verify Before Cutover
- **`json_array(subquery)` returning 0 rows now returns `[]` instead of `NULL`**—audit SQL/app logic expecting `IS NULL`.
- **Double custom `max_locks_per_transaction` settings:** Default doubled from `64` -> `128` due to internal lock allocation changes.
- **Update observability queries & alerts:**
  - Wait events renamed: `BUFFERPIN` -> `BUFFER` (`BufferPin` -> `BufferCleanup`); `BufferContent` -> `BufferShared` / `BufferShareExclusive` / `BufferExclusive`.
  - `pg_stat_subscription_stats.sync_error_count` renamed to **`sync_table_error_count`** (plus new `sync_seq_error_count`).
  - `log_lock_waits` is now **`on` by default**; `log_autovacuum_min_duration` now logs vacuums only (use `log_autoanalyze_min_duration` for analyzes).
- **Check MD5 logins & `postgres_fdw` `READ ONLY` transactions:** MD5 logins now warn (`md5_password_warnings`); `READ ONLY` transactions can no longer write via `postgres_fdw`.

### 3. Post-Upgrade Required Actions
- **Reindex FTS, `pg_trgm`, and `fuzzystrmatch` indexes (and recompute stored `tsvector`s)** on non-`libc` databases (ICU/builtin locale providers now drive FTS/`pg_trgm` character classification; Dutch & several Snowball stemmers also updated).
- **Run `vacuumdb --all --analyze-in-stages`** right after `pg_upgrade` (PG 19 now includes partitioned tables automatically!).

## Quick Pre-Upgrade Audit SQL

```sql
-- 1. Check for btree_gist inet/cidr indexes (pg_upgrade blocker!)
SELECT i.indexrelid::regclass, a.attname, t.typname
FROM pg_index i
JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey)
JOIN pg_type t ON t.oid = a.atttypid
JOIN pg_opclass opc ON opc.oid = ANY(i.indclass)
WHERE t.typname IN ('inet', 'cidr') AND opc.opcname LIKE 'gist_%_ops';

-- 2. Check for MD5 roles and CR/LF identifier names
SELECT rolname FROM pg_authid WHERE rolpassword LIKE 'md5%' OR rolname ~ E'[\r\n]';
```

## References
- [Complete PG 19.0 Breaking Changes & Incompatibilities](./references/breaking-changes-and-incompatibilities.md) — Every SQL, auth, config, monitoring, locale, and C-extension breaking change from Appendix E.1.2.
- [PostgreSQL 19.0 Flagship Features Quick Index](./references/pg19-flagship-features-index.md) — Categorized cheat sheet of PG 19's major new features mapped to the corresponding `postgresql-*` domain skill.
- [Upgrade Runbooks (`pg_upgrade` & Logical) & Appendix K Hard Limits](./references/upgrade-runbooks-and-limits.md) — `pg_upgrade` checklist, PG 19 `pg_dump`/`vacuumdb`/`pg_createsubscriber` improvements, and Appendix K limits table.
