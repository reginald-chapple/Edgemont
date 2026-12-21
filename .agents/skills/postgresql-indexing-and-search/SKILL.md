---
name: postgresql-indexing-and-search
description: >-
  Guides PostgreSQL 19 index design, access methods, full-text search, and
  fuzzy/trigram search: B-tree, Hash, GiST, SP-GiST, GIN, BRIN, and Bloom
  selection; multicolumn equality-then-range-then-sort ordering, INCLUDE
  covering indexes for Index-Only Scans, partial and expression indexes,
  CONCURRENTLY builds and indisvalid verification, tsvector/websearch_to_tsquery
  FTS with GIN + unaccent, pg_trgm LIKE/ILIKE acceleration, PG 19 inet/cidr
  built-in GiST opclass shift, and PG 19 locale-provider FTS/pg_trgm reindex
  requirements. Use when designing indexes or implementing search in PostgreSQL.
---

# PostgreSQL 19 Indexing, Full-Text Search & Trigrams

Authoritative indexing, search, and access-method guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 11 Indexes*, *Ch. 12 Full Text Search*, *Ch. 65 Built-in Index Access Methods*, *Appendix E.1 Release 19*, and *Appendix F `pg_trgm`/`unaccent`/`bloom`/`btree_gist`/`btree_gin`/`fuzzystrmatch`*).

> **Scope Distinction:** Use **`postgresql-indexing-and-search`** for choosing index types (B-tree/GIN/GiST/BRIN/Hash/SP-GiST/Bloom), multicolumn/partial/covering/expression indexes, `CONCURRENTLY` index lifecycle, full-text search (`tsvector`/`tsquery`), and `pg_trgm`. Use **`postgresql-query-planning-and-performance`** for reading `EXPLAIN (ANALYZE, BUFFERS, IO)`, planner statistics, and `pg_plan_advice`; **`postgresql-schema-and-ddl`** for constraints, partitioning, and `STORED` generated columns; and **`postgresql-localization-and-collations`** for ICU vs. libc collations.

## High-Priority Indexing & Search Rules

### 1. Access-Method Selection (Ch. 11.2, Ch. 65)
- **B-tree (default):** Equality (`=`), range (`<`, `<=`, `>`, `>=`, `BETWEEN`), `IS NULL`, `ORDER BY`, `LIKE 'prefix%'` (with `C` collation or `*_pattern_ops`), and `UNIQUE`/`PRIMARY KEY`.
- **GIN:** Multi-valued data where queries test containment/membership: `jsonb` (`@>`, `?`, `@?`, `@@`), arrays (`@>`, `&&`), `tsvector` (`@@`), and `pg_trgm` (`LIKE '%sub%'`, `%`). Higher write cost—avoid on high-churn columns unless needed.
- **GiST:** Geometric/spatial data, ranges (`&&`, `@>`, `-|-`), `EXCLUDE USING gist`, temporal `WITHOUT OVERLAPS` keys, nearest-neighbor `ORDER BY col <-> val` (`kNN`), and PG 19 built-in `inet`/`cidr` GiST opclasses (which replace legacy `btree_gist` `inet`/`cidr` opclasses!).
- **BRIN:** Very large, physically correlated append-only tables (e.g., billion-row time-series `created_at` logs). Tiny footprint (kilobytes vs. gigabytes), ideal when rows are inserted in monotonic order.
- **Hash / SP-GiST / Bloom:** Use Hash only for wide equality-only keys (`=`); SP-GiST for non-balanced partitioned spaces (IP prefixes, quadtrees, phone prefixes); Bloom for ad-hoc equality combinations across many columns (`a = 1 AND d = 2 AND g = 3`).

### 2. Multicolumn, Covering, Partial & Expression Indexes (Ch. 11.3–11.9)
- **Order multicolumn B-tree keys as Equality -> Range / Sort:** Put `=` predicates first, followed by range (`>`, `<`, `BETWEEN`) or `ORDER BY` columns. Match sort direction and `NULLS FIRST`/`NULLS LAST` when mixing `ASC`/`DESC`.
- **Use `INCLUDE (payload_cols)` for Index-Only Scans without bloating B-tree inner pages:** Non-key `INCLUDE` columns enable Index-Only Scans (provided `VACUUM` keeps the Visibility Map fresh) and let `UNIQUE` indexes cover extra columns without altering uniqueness.
- **Shrink hot indexes with Partial Indexes (`WHERE ...`):** Indexing only `WHERE status = 'pending'` or `WHERE deleted_at IS NULL` cuts index size and write amplification dramatically. Queries must repeat the matching predicate (or imply it) for the planner to use the partial index.
- **Never block production writes when building/rebuilding indexes:** Always use `CREATE INDEX CONCURRENTLY` and `REINDEX INDEX CONCURRENTLY` outside a transaction block, and verify `pg_index.indisvalid = true` afterward (a failed concurrent build leaves an unusable `INVALID` index that still slows writes!).

### 3. Full-Text Search & `pg_trgm` (Ch. 12, Appendix F)
- **Persist `tsvector` in a `STORED` generated column and index it with `GIN`:** `GENERATED ALWAYS AS (to_tsvector('english', coalesce(title,'') || ' ' || coalesce(body,''))) STORED` keeps FTS vectors automatically synchronized without triggers, and `GIN` beats `GiST` for read speed and exactness on static/mostly-read corpora.
- **Use `websearch_to_tsquery()` for user-entered search boxes:** Safely parses quoted phrases, `OR`, and `-excluded` terms without ever throwing syntax errors on arbitrary user input.
- **Use `pg_trgm` (GIN `gin_trgm_ops`) for substring `LIKE '%foo%'` / `ILIKE` and typo-tolerant fuzzy search:** B-tree cannot accelerate leading-wildcard `%foo%` queries; `pg_trgm` does.
- **PG 19 locale-provider upgrade warning:** Full-text search and `pg_trgm` now use the database's configured locale provider (ICU/builtin/libc) instead of always `libc`, and `fuzzystrmatch` (`dmetaphone`/`soundex`) updated non-ASCII handling. After `pg_upgrade` to PG 19 on non-libc databases, **reindex FTS/`pg_trgm`/`fuzzystrmatch` indexes and recompute stored `tsvector` columns**.

## Quick Inspection & Verification SQL

```sql
-- 1. Find INVALID indexes left behind by failed CREATE INDEX CONCURRENTLY
SELECT indexrelid::regclass AS invalid_index, indrelid::regclass AS table_name
FROM pg_index
WHERE NOT indisvalid;

-- 2. Inspect index usage vs. size to spot unused write-amplifying indexes
SELECT indexrelid::regclass AS idx, idx_scan, pg_size_pretty(pg_relation_size(indexrelid)) AS size
FROM pg_stat_user_indexes
ORDER BY idx_scan ASC, pg_relation_size(indexrelid) DESC
LIMIT 20;
```

## References
- [Index Access Methods: B-tree, GIN, GiST, SP-GiST, BRIN, Hash & Bloom](./references/index-types-and-access-methods.md) — Access-method trade-offs, `jsonb_path_ops`, `fastupdate`, `btree_gist`/`btree_gin`, BRIN `pages_per_range`, and PG 19 `inet`/`cidr` GiST opclass shift.
- [Multicolumn, Partial, Covering, Expression Indexes & Online Maintenance](./references/partial-expression-covering-and-maintenance.md) — Key ordering, Index-Only Scans + Visibility Map, collations & `*_pattern_ops`, `CONCURRENTLY` lifecycle, and bloat/unused index auditing.
- [Full-Text Search (`tsvector`/`tsquery`), `unaccent` & `pg_trgm`](./references/full-text-search-and-trigrams.md) — `STORED` `tsvector`, `websearch_to_tsquery`, weighted ranking, `ts_headline`, `pg_trgm` `ILIKE`/similarity, and PG 19 locale-provider reindex rules.
