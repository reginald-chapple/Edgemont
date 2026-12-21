# `jsonb`, SQL/JSON Constructors, `JSON_TABLE` & `jsonpath`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 8.14 JSON Types*, *Ch. 9.16 JSON Functions and Operators*, and *Appendix E.1 Release 19*).

## 1. `jsonb` vs. `json`

| Feature | `jsonb` (Recommended Default) | `json` |
|---|---|---|
| Storage | Parsed binary format | Exact input text string |
| Insert speed | Slightly slower (parses on write) | Faster (validates text only) |
| Query speed | Much faster (no re-parse) | Slow (re-parses on every access) |
| Key order & whitespace | Normalized; duplicate keys keep **last** value | Preserved verbatim |
| Indexing | GIN (`jsonb_ops`, `jsonb_path_ops`), B-tree, Hash | Expression indexes only |

## 2. Essential `jsonb` Operators & Mutators

```sql
-- Navigation: -> returns jsonb, ->> returns text, #> / #>> navigate paths
SELECT payload -> 'customer' ->> 'email',
       payload #>> '{shipping,address,postal_code}'
FROM orders;

-- Containment (@>) and key existence (?, ?|, ?&) — GIN indexable!
SELECT id FROM orders
WHERE payload @> '{"status": "paid", "tags": ["express"]}'
  AND payload ? 'tracking_number';

-- Immutable updates: || (shallow merge), - (delete key/index), #- (delete path), jsonb_set
UPDATE orders
SET payload = jsonb_set(payload, '{shipping,carrier}', '"ups"', true) - 'draft_flag'
WHERE id = $1;
```

- **Null-trap with `jsonb_set`:** If the replacement value is SQL `NULL`, `jsonb_set` returns SQL `NULL` (wiping the whole column!) unless you pass `'null'::jsonb` or use `jsonb_set_lax(..., null_value_treatment => 'use_json_null')`.
- **`jsonb_ops` vs. `jsonb_path_ops` GIN indexes:** `jsonb_ops` (default) supports `@>`, `?`, `?|`, `?&`, `@?`, `@@`. `jsonb_path_ops` is much smaller and faster for `@>`, `@?`, `@@`, but does **not** support `?`, `?|`, `?&`.

## 3. SQL/JSON Standard Constructors & Query Functions

PostgreSQL 19 supports full ISO SQL/JSON constructors, predicates, and `JSON_TABLE`:

### Constructors
```sql
SELECT json_object('id': u.id, 'email': u.email ABSENT ON NULL),
       json_array(SELECT t.name FROM user_tags t WHERE t.user_id = u.id)
FROM users u;
```
- **PG 19 breaking fix on `json_array(subquery)`:** When the subquery returns **zero rows**, `json_array(...)` now returns an **empty JSON array `[]`** (previously returned SQL `NULL`!).

### `JSON_VALUE`, `JSON_QUERY`, `JSON_EXISTS`
```sql
SELECT
    JSON_VALUE(doc, '$.total' RETURNING numeric DEFAULT 0 ON EMPTY ERROR ON ERROR) AS total,
    JSON_QUERY(doc, '$.items[*].sku' WITH WRAPPER) AS skus_json,
    JSON_EXISTS(doc, '$.items[*] ? (@.qty > 5)') AS has_bulk_item
FROM invoices;
```

### `JSON_TABLE` (Shredding Nested JSON into Relational Rows)
```sql
SELECT jt.*
FROM invoices i,
JSON_TABLE(
    i.doc,
    '$.items[*]'
    COLUMNS (
        line_no FOR ORDINALITY,
        sku     text    PATH '$.sku' ERROR ON EMPTY,
        qty     integer PATH '$.qty' DEFAULT 1 ON EMPTY,
        price   numeric PATH '$.price',
        NESTED PATH '$.discounts[*]' COLUMNS (
            discount_code text PATH '$.code'
        )
    )
) AS jt;
```
- `JSON_TABLE` is implicitly `LATERAL`, so it can reference columns from preceding `FROM` tables directly.

## 4. `jsonpath` & PG 19 String Methods

`jsonpath` provides XPath-like queries with filter predicates (`? (@.price < 100)`) and supports GIN indexes via `@?` (exists) and `@@` (predicate check):

```sql
-- GIN-indexable predicate check
SELECT id FROM catalog
WHERE spec @@ '$.variants[*].price < 50 && $.in_stock == true';
```

### New in PostgreSQL 19: Immutable `jsonpath` String Methods
PG 19 adds 8 string-manipulation methods directly inside `jsonpath` expressions (all immutable like their SQL counterparts):
- `.ltrim([chars])`, `.rtrim([chars])`, `.btrim([chars])`
- `.lower()`, `.upper()`, `.initcap()`
- `.replace(from, to)`
- `.split_part(delim, field)`

```sql
-- Normalize and extract domain from an email inside jsonpath (PG 19)
SELECT jsonb_path_query_first(
    profile,
    '$.email.btrim().lower().split_part("@", 2)'
)
FROM users;
```

### `strict` vs. `lax` Mode
- Default is `lax`: missing keys/out-of-bounds indices silently return empty, and arrays auto-unwrap on member access.
- Prefix with `strict` (`'strict $.customer.id'`) when structural mismatches should raise an error (or trigger `ON ERROR`).
