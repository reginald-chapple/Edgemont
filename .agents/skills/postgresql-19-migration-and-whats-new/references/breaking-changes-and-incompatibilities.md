# Complete PG 19.0 Breaking Changes & Incompatibilities

Reference distilled from **PostgreSQL 19.0 Documentation** (*Appendix E.1.2 Migration to Version 19* and *Appendix O Obsolete/Renamed Features*).

## 1. Hard `pg_upgrade` Blockers & Removals
1. **`btree_gist` `inet`/`cidr` indexes:** Default GiST opclass for `inet`/`cidr` switched from `btree_gist` to built-in GiST. `pg_upgrade` rejects clusters with `btree_gist` `inet`/`cidr` indexes—drop and recreate using built-in GiST.
2. **CR/LF in names:** Carriage returns (`\r`) and line feeds (`\n`) are forbidden in database, role, and tablespace names; `pg_upgrade` rejects them.
3. **RADIUS auth removed:** Remove any `radius` lines from `pg_hba.conf` before starting PG 19.
4. **`MULE_INTERNAL` encoding removed:** Dump and restore into `UTF8`.
5. **`standard_conforming_strings` forced `on`:** `escape_string_warning` removed; pre-PG 19 dumps generated with `standard_conforming_strings = off` will not load into PG 19.

## 2. SQL & Behavioral Changes
- **`json_array(subquery)` empty-set return:** Returns `[]` instead of `NULL` when the subquery produces zero rows.
- **`COPY FROM ... WHERE`:** Referencing system columns (`ctid`, `xmin`, etc.) is now disallowed.
- **`postgres_fdw` transaction mode:** Local `READ ONLY` and `DEFERRABLE` status now propagates to remote `postgres_fdw` sessions (blocking writes from `READ ONLY` transactions).
- **`psql` `\crosstabview`:** Now honors `\pset null`.

## 3. Configuration, Auth & Performance Changes
- **`max_locks_per_transaction` default doubled (64 -> 128):** Internal lock allocation changed; double previously tuned custom values to keep the same effective lock capacity.
- **MD5 password warnings:** Successful MD5 logins emit a warning (`md5_password_warnings = on`); migrate to `scram-sha-256`.
- **`password_expiration_warning_threshold`:** Defaults to `7d` (warns clients approaching `VALID UNTIL`).
- **`log_lock_waits`:** Defaults to **`on`** in PG 19.
- **`log_autovacuum_min_duration`:** Now governs **vacuum** logs only; configure `log_autoanalyze_min_duration` separately for auto-analyze logs.
- **Parallel vacuum cost sharing:** Parallel vacuum leaders and workers now share `vacuum_cost_limit` (parallel vacuum with cost-based delay may run slower than in PG 18 unless `vacuum_cost_limit` is raised).

## 4. Monitoring & System-View Renames
- **Wait events:**
  - Type `BUFFERPIN` -> **`BUFFER`**; event `BufferPin` -> **`BufferCleanup`**.
  - `BufferContent` removed -> replaced by **`BufferShared`**, **`BufferShareExclusive`**, and **`BufferExclusive`**.
- **Logical replication view:** `pg_stat_subscription_stats.sync_error_count` renamed to **`sync_table_error_count`** (with new `sync_seq_error_count`).

## 5. Locale, Full-Text Search & C Extension ABI Changes
- **FTS & `pg_trgm` locale provider:** Now use the database's locale provider (`icu`/`builtin`/`libc`) rather than always `libc`; Dutch & several Snowball stemmers updated; `fuzzystrmatch` non-ASCII handling changed. **Reindex FTS/`pg_trgm`/`fuzzystrmatch` indexes and recompute stored `tsvector`s** after `pg_upgrade`!
- **C extensions:** C11 required; `IndexAmRoutines` must be static; `get_relation_info_hook` removed in favor of `build_simple_rel_hook`; `bit*` typedefs replaced with `uint*`.
