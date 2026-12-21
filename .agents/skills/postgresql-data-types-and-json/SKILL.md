---
name: postgresql-data-types-and-json
description: >-
  Guides PostgreSQL 19 data type selection, JSONB/SQL-JSON, ranges, arrays, and
  encoding: exact numeric/bigint minor units vs float8 and avoiding money, text
  vs varchar(n)/char(n), timestamptz vs timestamp, uuidv7() and PG 19
  uuid<->bytea casts, PG 19 inet/cidr default GiST opclass shift, PG 19 oid8,
  PG 19 base64url/base32hex encode/decode, jsonb + JSON_TABLE + PG 19
  json_array() empty-array behavior and jsonpath string methods, and
  range/multirange/array/composite semantics. Use when choosing column types or
  querying JSONB, ranges, arrays, or temporal values.
---

# PostgreSQL 19 Data Types, JSONB/SQL-JSON, Ranges & Arrays

Authoritative data-type, SQL/JSON, range, and collection guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 8 Data Types*, *Ch. 9 Functions & Operators*, *Appendix B Date/Time Support*, *Appendix E.1 Release 19*, and *Appendix F `btree_gist`/`citext`/`hstore`/`uuid-ossp`*).

> **Scope Distinction:** Use **`postgresql-data-types-and-json`** for choosing column types, JSONB/SQL-JSON/jsonpath, ranges/multiranges, arrays, composites, domains, and encoding. Use **`postgresql-schema-and-ddl`** for `CREATE TABLE`, constraints, temporal keys, and partitioning; **`postgresql-indexing-and-search`** for GIN/GiST/B-tree indexing of `jsonb`, arrays, ranges, and `tsvector`; and **`postgresql-localization-and-collations`** for ICU collations and case/accent-insensitive text comparison.

## High-Priority Data Type & JSON Rules

### 1. Scalar, Monetary, Text & Temporal Defaults (Ch. 8.1–8.9)
- **Use `bigint` (minor units) or `numeric` for money—never `float8` or `money`:** Binary floats suffer rounding drift; the `money` type depends on `lc_monetary` locale formatting and loses currency awareness. Store exact integer minor units (`bigint` + ISO 4217 `text` currency code) or `numeric(p, s)`.
- **Default to `text` (with `CHECK (length(col) <= N)` if bounded) over `varchar(N)` and never use `char(N)`:** In PostgreSQL, `text` and `varchar(N)` share identical storage and performance; `char(N)` blank-pads values and causes subtle comparison/length bugs.
- **Always use `timestamptz` (`timestamp with time zone`) for instants:** `timestamptz` stores a UTC microsecond instant (8 bytes) and renders in session `TimeZone`. Reserve `timestamp` (without time zone) strictly for civil wall-clock schedules paired with an explicit IANA timezone column.
- **UUIDs & Binary Encoding (PG 19):** Prefer `uuidv7()` for time-ordered, B-tree-friendly primary keys (or `gen_random_uuid()` / `uuidv4()` for non-guessable tokens). PG 19 adds direct `uuid <-> bytea` casts and `base64url` / `base32hex` formats in `encode()`/`decode()`.
- **PG 19 `inet`/`cidr` & `oid8`:** PG 19 switches the default GiST opclass for `inet`/`cidr` from `btree_gist` to built-in `GiST` (clusters with legacy `btree_gist` `inet`/`cidr` indexes must drop/recreate them before `pg_upgrade`). PG 19 also introduces 64-bit unsigned `oid8` and `regdatabase`.

### 2. `jsonb`, SQL/JSON & `jsonpath` (Ch. 8.14, Ch. 9.16)
- **Always choose `jsonb` over `json` unless preserving exact raw whitespace/key order/duplicate keys:** `jsonb` parses once into binary form, deduplicates keys, supports GIN indexing, and executes path/containment queries (`@>`, `?`, `@?`, `@@`) dramatically faster.
- **Use SQL/JSON (`JSON_TABLE`, `JSON_VALUE`, `JSON_QUERY`, `JSON_EXISTS`) for typed extraction:** Avoids fragile nested `->>` casts and provides declarative `ON EMPTY` / `ON ERROR` handling.
- **PG 19 SQL/JSON updates:**
  - `json_array(SELECT ...)` returning zero rows now returns an **empty JSON array `[]`** (previously returned `NULL`!).
  - `jsonpath` adds immutable string methods: `.ltrim()`, `.rtrim()`, `.btrim()`, `.lower()`, `.upper()`, `.initcap()`, `.replace()`, and `.split_part()`.

### 3. Ranges, Multiranges & Arrays (Ch. 8.15–8.17)
- **Normalize discrete ranges to half-open `[lower, upper)`:** PostgreSQL automatically canonicalizes `int4range`, `int8range`, and `daterange` to `[a, b)`; adopt `[a, b)` consistently for continuous `tstzrange` and `numrange` as well, and guard against `'empty'` with `CHECK (NOT isempty(r))`.
- **Use `multirange` + `range_agg()` for non-contiguous schedules:** Eliminates ad-hoc gap-and-island SQL when computing availability or union/difference of intervals.
- **Remember PostgreSQL arrays are 1-based and ignore declared dimensions:** `integer[3]` is stored identically to `integer[]`; out-of-bounds subscripts return `NULL` rather than raising an error; use `= ANY($1)` (not `IN`) for bound array parameters.

## Quick Verification Patterns

```sql
-- 1. PG 19 UUID <-> bytea <-> base64url compact encoding
SELECT encode(uuidv7()::bytea, 'base64url');

-- 2. PG 19 jsonpath string methods + json_array() empty-set check
SELECT jsonb_path_query_first('{"code":"  Abc-123  "}'::jsonb, '$.code.btrim().lower()');
SELECT json_array(SELECT 1 WHERE false); -- Returns [] in PG 19 (not NULL)
```

## References
- [Core Scalar, Numeric, Temporal, UUID & Network Types](./references/core-scalar-and-temporal-types.md) — Exact numeric vs float, `timestamptz`/`interval` pitfalls, `uuidv7()`, PG 19 `uuid<->bytea`, `base64url`/`base32hex`, `inet`/`cidr` GiST change, `enum` vs lookup tables, and `DOMAIN`s.
- [`jsonb`, SQL/JSON Constructors, `JSON_TABLE` & `jsonpath`](./references/jsonb-and-sql-json.md) — `json` vs `jsonb`, containment & update operators, `JSON_TABLE`/`JSON_VALUE`, PG 19 `json_array()` and `jsonpath` string methods.
- [Ranges, Multiranges, Arrays & Composite Types](./references/ranges-multiranges-arrays-and-composites.md) — Range canonicalization, `&&`/`@>`/`-|-` operators, `multirange`/`range_agg()`, array quirks (`ANY`, `unnest`, `NULL`), and composite types.
