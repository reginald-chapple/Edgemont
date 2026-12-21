# Temporal Tables & Declarative Partitioning

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5.7 Temporal Tables* and *Ch. 5.13 Table Partitioning*).

## 1. Temporal Tables (Application Time)

PostgreSQL natively models **application-time** history using range or multirange columns (`daterange`, `tstzrange`, `datemultirange`, `tstzmultirange`) with half-open bounds `[start, end)` so adjacent periods meet without overlapping or leaving gaps.

### Temporal Primary Keys & Unique Constraints (`WITHOUT OVERLAPS`)
A temporal key pairs one or more scalar columns with a final range/multirange column marked `WITHOUT OVERLAPS`. Internally, PostgreSQL backs it with a GiST index (install `btree_gist` when scalar columns use standard types like `integer`, `bigint`, `text`, or `uuid`):

```sql
CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE TABLE product_prices (
    product_id bigint    NOT NULL,
    price_cents bigint   NOT NULL CHECK (price_cents >= 0),
    valid_at   daterange NOT NULL,
    PRIMARY KEY (product_id, valid_at WITHOUT OVERLAPS)
);

-- Adjacent non-overlapping periods for the same product are valid:
INSERT INTO product_prices (product_id, price_cents, valid_at) VALUES
    (5, 500, '[2025-01-01, 2026-01-01)'),
    (5, 800, '[2026-01-01, infinity)');
```

**Invariants enforced automatically:**
- The `WITHOUT OVERLAPS` column is implicitly `NOT NULL` (for `PRIMARY KEY`).
- Empty ranges (`'empty'`) and empty multiranges (`'{}'`) are **forbidden** on both temporal `PRIMARY KEY` and temporal `UNIQUE` constraints.
- Equivalent to `EXCLUDE USING gist (product_id WITH =, valid_at WITH &&)` plus non-empty enforcement.

### Temporal Foreign Keys (`PERIOD`)
A temporal foreign key guarantees that the referenced parent entity exists across the **entire** time span of the child row—even if that span is covered by multiple contiguous parent rows!

```sql
CREATE TABLE product_variants (
    variant_id bigint    NOT NULL,
    product_id bigint    NOT NULL,
    label      text      NOT NULL,
    valid_at   daterange NOT NULL,
    PRIMARY KEY (variant_id, valid_at WITHOUT OVERLAPS),
    FOREIGN KEY (product_id, PERIOD valid_at)
        REFERENCES product_prices (product_id, PERIOD valid_at)
);
```

- Because `product_prices` covers `[2025-01-01, 2026-01-01)` and `[2026-01-01, infinity)`, a variant with `valid_at = '[2025-06-01, 2026-06-01)'` is **valid** (the union of matching parent rows contains the child's range).
- If a gap exists in the parent timeline (e.g., parent missing `2026-01-01`), the `INSERT`/`UPDATE` fails with a foreign key violation.
- Always index `(product_id, valid_at)` with GiST on the child table to keep parent updates/deletes fast.

---

## 2. Declarative Partitioning

Use partitioning when a single table grows large enough (typically tens of GBs or hundreds of millions of rows) that bulk retention drops (`DROP TABLE`/`DETACH PARTITION`), index locality, or vacuum isolation materially improve operations.

### Partitioning Strategies
1. **`RANGE`:** Best for time-series / append-mostly event logs (`created_at`), financial periods, or monotonic IDs. Bounds are inclusive lower (`FROM`), exclusive upper (`TO`).
2. **`LIST`:** Best for discrete low-cardinality keys (region, country, status).
3. **`HASH`:** Best for even distribution when no natural range/list key exists (`MODULUS m, REMAINDER r`).

```sql
CREATE TABLE audit_events (
    id          bigint GENERATED ALWAYS AS IDENTITY,
    occurred_at timestamptz NOT NULL,
    actor_id    bigint      NOT NULL,
    payload     jsonb       NOT NULL,
    PRIMARY KEY (occurred_at, id)  -- MUST include partition key!
) PARTITION BY RANGE (occurred_at);

CREATE TABLE audit_events_2026_11 PARTITION OF audit_events
    FOR VALUES FROM ('2026-11-01 00:00:00+00') TO ('2026-12-01 00:00:00+00');

CREATE TABLE audit_events_2026_12 PARTITION OF audit_events
    FOR VALUES FROM ('2026-12-01 00:00:00+00') TO ('2027-01-01 00:00:00+00');
```

### Key Rules & Limitations
- **Unique/PK/Exclude constraints:** Every `PRIMARY KEY`, `UNIQUE`, or `EXCLUDE` constraint on a partitioned table **must include all columns of the partition key**.
- **Generated columns:** Cannot be used in the partition key.
- **Row movement:** Updating a row's partition key automatically moves it to the target partition (executed as an internal delete + insert, firing delete/insert triggers and potentially hitting concurrency errors if another transaction concurrently updates the same row).
- **`DEFAULT` partitions:** Catch unmatched rows, but attaching a new partition later requires scanning the entire `DEFAULT` partition under lock to verify no rows belong in the new partition. Pre-creating future partitions ahead of time is strongly preferred.

### Safe Online Partition Lifecycle (`ATTACH` / `DETACH`)

**Fast, low-lock `ATTACH PARTITION`:**
If you add a matching `CHECK` constraint to the standalone table *before* attaching it, PostgreSQL skips scanning the table while holding the parent lock:
```sql
ALTER TABLE audit_events_2027_01
    ADD CONSTRAINT chk_2027_01
    CHECK (occurred_at >= '2027-01-01 00:00:00+00' AND occurred_at < '2027-02-01 00:00:00+00');

ALTER TABLE audit_events
    ATTACH PARTITION audit_events_2027_01
    FOR VALUES FROM ('2027-01-01 00:00:00+00') TO ('2027-02-01 00:00:00+00');

-- Optional cleanup once attached:
ALTER TABLE audit_events_2027_01 DROP CONSTRAINT chk_2027_01;
```

**Non-blocking `DETACH PARTITION CONCURRENTLY`:**
```sql
-- Takes SHARE UPDATE EXCLUSIVE instead of ACCESS EXCLUSIVE on parent
ALTER TABLE audit_events DETACH PARTITION audit_events_2025_01 CONCURRENTLY;
-- If interrupted, complete with:
-- ALTER TABLE audit_events DETACH PARTITION audit_events_2025_01 FINALIZE;
```
Note: `DETACH CONCURRENTLY` cannot run inside an explicit transaction block and is disallowed if a `DEFAULT` partition exists when foreign keys reference the partitioned table in certain configurations.

### Partition Pruning
PostgreSQL prunes irrelevant partitions at **plan time** (constants/parameters in static plans) and **execution time** (joins, `PREPARE`d statements, subqueries) when `enable_partition_pruning = on` (default).
- **Do:** `WHERE occurred_at >= '2026-11-01' AND occurred_at < '2026-12-01'`
- **Don't:** `WHERE date_trunc('month', occurred_at) = '2026-11-01'` (prevents pruning!)
- Verify pruning in `EXPLAIN (ANALYZE)`—pruned partitions appear as `(never executed)` or disappear from the `Append` node entirely.
