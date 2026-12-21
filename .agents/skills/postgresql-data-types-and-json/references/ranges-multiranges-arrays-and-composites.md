# Ranges, Multiranges, Arrays & Composite Types

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 8.15 Arrays*, *Ch. 8.16 Composite Types*, *Ch. 8.17 Range Types*, and *Ch. 9.19–9.20*).

## 1. Range & Multirange Types

Built-in range / multirange pairs:
- **Discrete (auto-canonicalized to `[lower, upper)`):** `int4range`/`int4multirange`, `int8range`/`int8multirange`, `daterange`/`datemultirange`.
- **Continuous (preserves supplied `[`/`(` and `]`/`)` bounds):** `numrange`/`nummultirange`, `tsrange`/`tsmultirange`, `tstzrange`/`tstzmultirange`.

```sql
-- Always use half-open '[)' bounds for continuous ranges so adjacent slots tile cleanly
SELECT tstzrange('2026-12-14 09:00+00', '2026-12-14 10:00+00', '[)');

-- Unbounded upper bound (NULL or omitted in literal)
SELECT daterange('2026-01-01', NULL, '[)'); -- [2026-01-01,)
```

### Key Range Operators & Functions
| Operator | Meaning | Example |
|---|---|---|
| `@>` / `<@` | Contains element or range / contained by | `during @> now()` |
| `&&` | Overlaps (used in `EXCLUDE USING gist`) | `r1 && r2` |
| `-|-` | Strictly adjacent (no gap, no overlap) | `'[1,5)'::int4range -|- '[5,10)'::int4range` |
| `<<` / `>>` | Strictly left of / strictly right of | `r1 << r2` |
| `+` / `*` / `-` | Union (must overlap/touch), intersection, difference | `r1 * r2` |

- **Empty range trap:** `'[2026-01-01, 2026-01-01)'::daterange` evaluates to `'empty'`. An `'empty'` range never overlaps (`&&`) anything—so a plain `EXCLUDE USING gist` won't stop `'empty'` rows unless you also add `CHECK (NOT isempty(during))` (or use a temporal `WITHOUT OVERLAPS` constraint, which forbids `'empty'` automatically).
- **Difference/Union across gaps:** On single ranges, `r1 - r2` fails if `r2` splits `r1` into two pieces! Cast to a **multirange** (`tstzmultirange(r1) - tstzmultirange(r2)`) or aggregate with `range_agg(during)` to handle gaps effortlessly:
  ```sql
  -- Compute free slots by subtracting booked multirange from business hours
  SELECT tstzmultirange(business_hours) - coalesce(range_agg(b.during), '{}') AS free_slots
  FROM schedules s
  LEFT JOIN bookings b ON b.room_id = s.room_id AND b.during && s.business_hours
  GROUP BY s.room_id, s.business_hours;
  ```

## 2. Arrays (Ch. 8.15)

```sql
CREATE TABLE articles (
    id   bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tags text[] NOT NULL DEFAULT '{}'
);
```

### Critical PostgreSQL Array Quirks
1. **1-based indexing by default:** `tags[1]` is the first element. Out-of-bounds access returns `NULL` instead of an error.
2. **Declared bounds are ignored:** `text[5]` and `text[][]` are stored identically to `text[]` (dimensionality/size is not enforced at runtime—use `CHECK (cardinality(tags) <= 5)`).
3. **`cardinality()` vs. `array_length()`:** Always prefer `cardinality(arr)`! For an empty array `'{}'`, `array_length('{}'::text[], 1)` returns **`NULL`**, whereas `cardinality('{}'::text[])` returns **`0`**.
4. **Parameterized `IN` lists:** Never build dynamic `IN ($1, $2, ...)` strings—pass a single typed array parameter and write `WHERE id = ANY($1::bigint[])` (B-tree indexable!).
5. **Containment & overlap (`@>`, `<@`, `&&`):** Index with GIN (`CREATE INDEX ... ON articles USING gin (tags);`).
6. **`unnest()` with `WITH ORDINALITY`:** Preserves element positions when expanding arrays into rows:
   ```sql
   SELECT elem, pos
   FROM unnest(ARRAY['alpha', 'beta', 'gamma']) WITH ORDINALITY AS u(elem, pos);
   ```
7. **`NULL`s in `array_agg`:** `array_agg(col)` includes `NULL`s (returning `{NULL}` instead of `{}`). Use `coalesce(array_agg(col) FILTER (WHERE col IS NOT NULL), '{}')` when you want clean non-null arrays.

## 3. Composite Types (Ch. 8.16)

```sql
CREATE TYPE address AS (
    street      text,
    city        text,
    postal_code text
);
```
- **Field access requires parentheses around column names:** `SELECT (shipping_addr).city FROM orders;` (writing `shipping_addr.city` is parsed as `table.column`).
- **`IS NULL` / `IS NOT NULL` trap:** For `ROW(1, NULL)`:
  - `ROW(1, NULL) IS NULL` is **`FALSE`** (only `TRUE` when *every* field is `NULL`).
  - `ROW(1, NULL) IS NOT NULL` is **`FALSE`** (only `TRUE` when *every* field is non-`NULL`).
  - Use `IS DISTINCT FROM NULL` if you mean "not an all-null composite".
- **When to prefer `jsonb` or normalized columns:** Evolving composite types (`ALTER TYPE ... ADD ATTRIBUTE`) requires exclusive locks on all tables storing them and complicates client driver mapping. Use composite types mainly for PL/pgSQL return types, row-value comparisons `(a, b) > (c, d)`, or strictly fixed value tuples.
