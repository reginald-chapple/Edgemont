# Collation Version Drift, OS Upgrades & Reindexing Procedures

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 23.2.2 Managing Collations*, *Appendix E.1 Release 19*, and *Part VI `ALTER COLLATION` / `ALTER DATABASE`*).

## 1. Why Collation Version Changes Corrupt Indexes

B-tree indexes store keys in sorted order according to the column's collation. If the underlying OS `glibc` or `libicu` library is upgraded (e.g., upgrading Debian/Ubuntu/Alpine base container images or moving a streaming replica to a newer OS), Unicode sort rules can change subtly.
- **Result:** Existing B-tree pages are no longer sorted according to the new library's comparator!
- **Symptoms:** Queries using `WHERE col = 'foo'` silently miss rows that exist in the table, `UNIQUE` constraints allow duplicate keys to be inserted, and `ORDER BY` returns misordered rows.

### Streaming Replication Warning
**Primary and all physical standbys MUST run identical `glibc` / `libicu` versions** if they share `libc` or `icu` collations! Because physical replication replays raw B-tree page WAL bytes, mismatched OS/ICU libraries between primary and standby will immediately produce corrupted index lookups on the standby. (Using `builtin` `PG_UNICODE_FAST` / `C.UTF-8` as the database default eliminates this hazard completely.)

## 2. Detecting Collation Version Mismatches

PostgreSQL records the collation version at database/collation creation time (`pg_database.datcollversion`, `pg_collation.collversion`) and compares it against the live OS/ICU library on connection/use, emitting:
```text
WARNING:  database "app" has a collation version mismatch
DETAIL:  The database was created using collation version 2.31, but the operating system provides version 2.36.
HINT:  Rebuild all objects in this database that use the default collation and run ALTER DATABASE app REFRESH COLLATION VERSION.
```

Audit all mismatched collations proactively after any OS or container upgrade:
```sql
SELECT collname, collprovider, collversion AS recorded,
       pg_collation_actual_version(oid) AS actual
FROM pg_collation
WHERE collversion IS NOT NULL
  AND collversion <> pg_collation_actual_version(oid);
```

## 3. Safe Remediation Runbook

**NEVER run `REFRESH COLLATION VERSION` before reindexing!** Refreshing only updates the stored version string—it does **not** fix corrupted indexes.

1. **Identify affected indexes** (all B-tree/GiST/GIN indexes on collatable text/varchar/char/domain columns using the affected collation, plus `pg_constraint` CHECK/partition bounds referencing text order):
   ```sql
   SELECT DISTINCT i.indexrelid::regclass AS index_name, i.indrelid::regclass AS table_name
   FROM pg_index i
   JOIN pg_depend d ON d.objid = i.indexrelid
   WHERE d.refclassid = 'pg_collation'::regclass;
   ```
2. **Rebuild affected indexes online** (outside a transaction block):
   ```sql
   REINDEX INDEX CONCURRENTLY idx_users_email;
   -- Or for an entire database (when maintenance window or concurrent reindex is feasible):
   -- REINDEX DATABASE CONCURRENTLY app;
   ```
3. **Verify index consistency (optional but recommended on critical tables):** Use `amcheck` (`bt_index_check` / `bt_index_parent_check`).
4. **Refresh the recorded collation version only after reindexing completes:**
   ```sql
   ALTER COLLATION "en-US-x-icu" REFRESH VERSION;
   -- For the database default collation:
   ALTER DATABASE app REFRESH COLLATION VERSION;
   ```

## 4. PG 19 Specific Upgrade Note (FTS, `pg_trgm`, `fuzzystrmatch`)

When upgrading to **PostgreSQL 19** via `pg_upgrade`:
- Databases using a non-`libc` locale provider (`icu` or `builtin`) now classify FTS and `pg_trgm` characters using that locale provider instead of `libc`.
- `fuzzystrmatch` (`dmetaphone`/`soundex`/`metaphone`/`difference`) updated non-ASCII character handling.
- **Action:** Reindex all FTS, `pg_trgm`, and `fuzzystrmatch` indexes and recompute any persisted `tsvector` columns after upgrading to PG 19.
