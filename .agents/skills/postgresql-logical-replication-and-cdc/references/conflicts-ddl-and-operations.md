# Conflicts, DDL Evolution & Zero-Downtime Logical Upgrades

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 29.5–29.10* and *Appendix E.1 Release 19*).

## 1. Conflict Detection & Resolution

Logical replication apply workers stop and retry in a loop on constraint violations (e.g., duplicate PK on `INSERT`) unless configured otherwise:
- **`disable_on_error = true`:** Automatically disables the subscription on error instead of spinning in a crash-retry loop, preserving logs and CPU while you inspect.
- **Skipping a single poisoned transaction:**
  1. Find the failing transaction's finish LSN in the subscriber's PostgreSQL log.
  2. Skip it cleanly:
     ```sql
     ALTER SUBSCRIPTION sub_analytics SKIP (lsn = '0/18A4B210');
     ALTER SUBSCRIPTION sub_analytics ENABLE;
     ```
- **PG 19 `retain_dead_tuples` & `update_deleted` tracking:** Enabling `retain_dead_tuples` on a subscription retains dead tuple info needed to accurately detect when an incoming `UPDATE` targets a row concurrently deleted on the subscriber—incrementing `pg_stat_subscription_stats.update_deleted` instead of silently misclassifying it as `update_missing`.
- **PG 19 split sync error counters:** `pg_stat_subscription_stats` now separates **`sync_table_error_count`** (renamed from `sync_error_count`) and **`sync_seq_error_count`**.

## 2. Safe DDL Rollout Order

Because PostgreSQL logical replication does **not** replicate DDL statements:
1. **Adding a column / table:**
   - Apply `ALTER TABLE ... ADD COLUMN` on the **subscriber first**, then on the **publisher**.
   - For a new table added to an existing publication, run `ALTER SUBSCRIPTION sub_name REFRESH PUBLICATION;` on the subscriber.
2. **Dropping a column:**
   - Drop on the **publisher first** (or remove from publication column list), wait for subscriber to catch up, then drop on the **subscriber**.
3. **Changing a column type:**
   - Prefer expand-and-contract (add new column on subscriber -> publisher -> backfill -> switch app -> drop old column) to avoid breaking apply workers mid-stream.

## 3. Zero-Downtime Major Version Upgrades via Logical Replication

When `pg_upgrade` downtime is unacceptable (or changing OS/architecture/locale provider):
1. Provision a new PostgreSQL 19 cluster and load schema-only DDL (`pg_dump --schema-only`).
2. Create publication (`FOR ALL TABLES` + in PG 19 `FOR ALL SEQUENCES` when publisher is PG 19+) and subscription with `copy_data = true`.
3. Wait until initial table sync completes (`pg_subscription_rel.srsubstate = 'r'`) and replay lag approaches 0 bytes.
4. Quiesce writes briefly on the old primary (seconds), sync final WAL + sequences (`REFRESH SEQUENCES` on PG 19+, or script `setval()` from older publishers), drop subscription, and point applications to the new PostgreSQL 19 primary!
