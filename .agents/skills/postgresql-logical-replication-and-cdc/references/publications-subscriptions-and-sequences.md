# Publications, Subscriptions, Row Filters & PG 19 Sequence Replication

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 29 Logical Replication*, *Part VI `CREATE PUBLICATION`/`CREATE SUBSCRIPTION`*, and *Appendix E.1 Release 19*).

## 1. PG 19 Online Activation Without Restart

Historically, enabling logical replication required changing `wal_level = logical` and **restarting** the primary.
- **In PostgreSQL 19:** When `wal_level = replica`, creating the first logical replication slot automatically enables logical WAL logging online (and dropping the last logical slot reverts it automatically).
- Inspect actual active WAL level via:
  ```sql
  SHOW effective_wal_level;
  SELECT effective_wal_level FROM pg_control_checkpoint();
  ```

## 2. Creating Publications & Subscriptions

### Publisher
```sql
-- Publish selected tables with column lists and row filters
CREATE PUBLICATION pub_analytics FOR TABLE
    app.orders (id, customer_id, status, total_cents, created_at)
        WHERE (status <> 'draft'),
    app.customers (id, region, tier);

-- PG 19: Publish all sequences for seamless failover / major-version upgrade!
CREATE PUBLICATION pub_sequences FOR ALL SEQUENCES;
```

- **Row filter & column list constraints:**
  - Row filter expressions may only reference columns in the table's `REPLICA IDENTITY` (for `UPDATE`/`DELETE` filtering) and must use strictly `IMMUTABLE` built-in functions.
  - Every `REPLICA IDENTITY` column must be included in the column list if publishing `UPDATE`/`DELETE`.
- **Partitioned tables:** Set `WITH (publish_via_partition_root = true)` when you want changes published under the parent partitioned table name (essential when subscriber has different partitioning or a single unpartitioned table).

### Subscriber
```sql
-- Standard connection string (or PG 19: reference a foreign server via CREATE SUBSCRIPTION ... SERVER)
CREATE SUBSCRIPTION sub_analytics
    CONNECTION 'host=primary.internal port=5432 dbname=app user=rep_user sslmode=verify-full'
    PUBLICATION pub_analytics, pub_sequences
    WITH (
        copy_data = true,
        streaming = parallel,
        disable_on_error = false
    );
```
- **PG 19 per-subscription/user `wal_receiver_timeout`:** You can now configure `wal_receiver_timeout` per subscription or role instead of globally, accommodating heterogeneous WAN vs. LAN subscribers.
- **PG 19 sequence synchronization:** Subscribers automatically sync published sequences on creation and on `ALTER SUBSCRIPTION sub_name REFRESH SEQUENCES;` (or `REFRESH PUBLICATION`), eliminating manual `setval()` scripts during logical upgrades!

## 3. `REPLICA IDENTITY` Modes

| Mode | WAL Overhead | Subscriber Lookup | When to Use |
|---|---|---|---|
| `DEFAULT` (Primary Key) | Minimal (PK only) | Index lookup (fast) | Default for 99% of tables |
| `USING INDEX idx_name` | Minimal (unique key) | Index lookup (fast) | Tables without PK but with a `UNIQUE NOT NULL` non-deferrable index |
| `FULL` | **High** (entire old row!) | Seq scan if no index | Only for small tables without any unique key |
| `NOTHING` | None | N/A (`UPDATE`/`DELETE` blocked!) | Append-only (`INSERT`-only) tables |
