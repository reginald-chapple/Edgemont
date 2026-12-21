# Index Access Methods: B-tree, GIN, GiST, SP-GiST, BRIN, Hash & Bloom

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 11.2 Index Types*, *Ch. 65 Built-in Index Access Methods*, *Appendix E.1*, and *Appendix F `bloom`/`btree_gin`/`btree_gist`*).

## 1. Access-Method Selection Matrix

| Access Method | Supported Operators / Predicates | Write Cost | Size | Best For |
|---|---|---|---|---|
| **B-tree** (default) | `<`, `<=`, `=`, `>=`, `>`, `BETWEEN`, `IN`, `IS [NOT] NULL`, `ORDER BY`, `LIKE 'abc%'` | Low–Medium | Medium | General OLTP lookups, uniqueness, sorting, pagination |
| **GIN** | `@>`, `<@`, `?`, `?|`, `?&`, `@@`, `@?`, `&&`, `LIKE '%abc%'` (`pg_trgm`) | High (batched via `fastupdate`) | Medium–Large | `jsonb`, arrays, `tsvector` FTS, `pg_trgm` substring search |
| **GiST** | `&&`, `@>`, `<@`, `-|-`, `<<`, `>>`, `<->` (kNN), `inet`/`cidr` subnet ops | Medium | Medium | Ranges, `EXCLUDE USING gist`, temporal `WITHOUT OVERLAPS`, spatial/kNN, `inet`/`cidr` |
| **SP-GiST** | Space-partitioned trees (quadtree, k-d tree, radix tree) | Medium | Small–Medium | Non-balanced data: `inet`, `point`, `box`, `range`, prefix text |
| **BRIN** | Min/max/bloom summaries per block range (`pages_per_range`) | Very Low | Tiny (KBs) | Multi-GB append-only time-series / monotonic columns |
| **Hash** | `=` only | Low | Small | Very wide equality-only columns (e.g., long URLs/hashes) |
| **Bloom** (contrib) | `=` across arbitrary column subsets | Low | Compact | Ad-hoc multi-column equality filtering across 5–20 columns |

## 2. B-tree Internals & Tuning (Ch. 65.1)
- **Deduplication (`deduplicate_items = on` by default):** Automatically compresses duplicate index keys into posting lists, drastically shrinking low-cardinality B-tree indexes.
- **HOT (Heap-Only Tuple) updates:** If an `UPDATE` modifies **only** unindexed columns and free space exists on the same heap page, PostgreSQL skips updating **all** indexes on the table! Set `WITH (fillfactor = 80)` on heavily updated tables to preserve HOT update headroom.
- **Bottom-up index deletion:** B-tree automatically cleans dead tuple pointers on page splits caused by non-HOT updates, curbing index bloat.

## 3. GIN Tuning & Operator Classes (Ch. 65.4)
- **`jsonb_ops` (default) vs. `jsonb_path_ops`:**
  - `jsonb_ops` supports `@>`, `?`, `?|`, `?&`, `@?`, `@@`.
  - `jsonb_path_ops` hashes full key-value paths—typically 2–3× smaller and faster for `@>`, `@?`, `@@`, but does **not** support key-existence operators (`?`, `?|`, `?&`).
- **`fastupdate` & `gin_pending_list_limit`:** By default (`fastupdate = on`), GIN buffers writes in an unsorted pending list (up to `gin_pending_list_limit`, default `4MB`) and flushes them in bulk. When a single unlucky query triggers a pending-list flush, latency spikes! For latency-sensitive OLTP tables with moderate writes, consider `WITH (fastupdate = off)` or tuning `gin_pending_list_limit` smaller + frequent autovacuum.
- **`btree_gin`:** Adds GIN operator classes for scalar types (`int4`, `int8`, `text`, `timestamptz`) so you can combine a scalar equality column with an array/`jsonb`/`tsvector` column in one GIN index.

## 4. GiST, `btree_gist` & PG 19 `inet`/`cidr` Shift (Ch. 65.3, Appendix F.8)
- **Nearest-neighbor (`kNN`) ordering:** GiST supports `ORDER BY col <-> target LIMIT k` directly from the index (e.g., nearest points or most similar `pg_trgm` strings).
- **`btree_gist`:** Required when combining scalar equality (`room_id WITH =`) with range overlap (`during WITH &&`) in `EXCLUDE USING gist` or temporal `PRIMARY KEY (id, valid_at WITHOUT OVERLAPS)`.
- **PG 19 breaking change for `inet`/`cidr`:** PostgreSQL 19 switches the default GiST opclass for `inet` and `cidr` away from `btree_gist` to the built-in `GiST` opclass (`inet_ops`), because `btree_gist`'s `inet`/`cidr` opclasses could return incomplete results. `pg_upgrade` blocks clusters containing `btree_gist` `inet`/`cidr` indexes—recreate them with the built-in GiST opclass before upgrading.

## 5. BRIN (Ch. 65.5)
```sql
-- Ideal for append-only event tables ordered by occurred_at
CREATE INDEX idx_events_occurred_brin
    ON events USING brin (occurred_at timestamptz_minmax_multi_ops)
    WITH (pages_per_range = 32, autosummarize = on);
```
- **`minmax_multi_ops`:** Stores multiple min/max summary intervals per block range—far more resilient than default `minmax_ops` when rows arrive slightly out of order.
- **`bloom_ops`:** Summarizes distinct equality values per block range (e.g., correlated `tenant_id` or `batch_id` in append-only tables).
- **When BRIN fails:** If rows are randomly scattered across heap pages (e.g., random `uuidv4` or frequent updates moving rows), every block range spans `[min, max]` and BRIN degrades into a full sequential scan.

## 6. Bloom Extension (Appendix F.6)
```sql
CREATE EXTENSION IF NOT EXISTS bloom;

CREATE INDEX idx_items_bloom ON items
    USING bloom (c1, c2, c3, c4, c5, c6)
    WITH (length = 80, col1 = 2, col2 = 2, col3 = 4);
```
- Lossy signature index (always rechecks heap tuples via Bitmap Heap Scan) that handles arbitrary combinations of `=` filters without building $2^N$ B-tree permutations.
