# SQL Lexical Syntax, `NULL` Logic & Type Conversion

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 4 SQL Syntax*, *Ch. 10 Type Conversion*, and *Appendix E.1.2 Release 19 Migration*).

## 1. Lexical Rules & PG 19 Breaking Changes

### `standard_conforming_strings` Always `on` (PG 19)
- In PostgreSQL 19, `standard_conforming_strings` is **permanently `on`** and `escape_string_warning` has been removed.
- Backslashes inside standard single-quoted strings (`'C:\new\file'`) are strictly literal characters.
- Use C-style escape strings (`E'line1\nline2'`) only when you explicitly want backslash escape processing.
- Use **dollar-quoted strings** (`$body$...$body$`) for function bodies, regexes, or JSON fixtures containing single quotes and backslashes.

### Identifiers & Case Folding
- **Unquoted identifiers fold to lowercase:** `SELECT UserName FROM Orders` resolves to `username` and `orders`.
- **Quoted identifiers preserve exact case and spaces:** `"UserName"` is distinct from `username`. Avoid mixed-case quoted identifiers—they force quoting everywhere.
- **Identifier length limit:** 63 bytes (`NAMEDATALEN - 1`); longer identifiers are silently truncated with a `NOTICE`.
- **PG 19 security restriction:** Carriage returns (`\r`) and line feeds (`\n`) are forbidden in database, role, and tablespace names.

### Numeric & Type Cast Syntax
- Underscore digit separators are supported for readability: `1_000_000`, `0xFF_FF`, `0b1010_0101`.
- Prefer `expr::type` (PostgreSQL shorthand) or `CAST(expr AS type)` (SQL standard). Note that `::` binds very tightly (higher precedence than unary minus: `-1::int` parses as `-(1::int)`, whereas `'-1'::int` parses as `-1`).

## 2. Three-Valued Logic (`NULL` Semantics)

SQL booleans have three states: `TRUE`, `FALSE`, and `UNKNOWN` (`NULL`).

| Expression | Result | Pitfall / Correct Form |
|---|---|---|
| `NULL = NULL` | `UNKNOWN` (`NULL`) | Use `IS NULL` / `IS NOT DISTINCT FROM` |
| `x <> NULL` | `UNKNOWN` (`NULL`) | Use `x IS NOT NULL` / `x IS DISTINCT FROM y` |
| `NOT (UNKNOWN)` | `UNKNOWN` | `WHERE NOT (a = b)` drops rows where `a` or `b` is `NULL` |
| `CHECK (price > 0)` with `price = NULL` | **Passes!** | Always pair `CHECK` with `NOT NULL` |
| `x NOT IN (1, NULL)` | `UNKNOWN` (0 rows!) | Use `NOT EXISTS (...)` |
| `ROW(1, NULL) IS NULL` | `FALSE` | `IS NULL` on a composite is only `TRUE` if **all** fields are `NULL`; `IS NOT NULL` is only `TRUE` if **no** field is `NULL`! |

- **Sorting `NULL`s:** By default, `NULL`s sort **last** on `ASC` (`NULLS LAST`) and **first** on `DESC` (`NULLS FIRST`). Specify `NULLS LAST` explicitly on `DESC` queries and matching indexes (`CREATE INDEX ... (score DESC NULLS LAST)`).

## 3. Type Conversion & Overload Resolution (Ch. 10)

Understanding how PostgreSQL resolves untyped string literals (`'42'`), parameters (`$1`), and overloaded operators/functions prevents subtle runtime errors and index misses.

### Resolution Order
1. **Exact match** on all argument types.
2. **Untyped literals (`unknown`)** adopt the target type of the other operand or candidate function parameter (preferring the category's *preferred* type such as `text`, `float8`, `timestamptz` if multiple candidates exist).
3. **Implicit casts** (e.g., `int2` -> `int4` -> `int8` -> `numeric` -> `float8`). Assignment casts (e.g., `numeric` -> `int4`) are applied only during `INSERT`/`UPDATE` storage, not in expressions.

### Common Traps
- **Index-killing implicit casts:** Comparing a `varchar`/`text` column to an `integer` parameter, or a `bigint` column to a `numeric` parameter, can prevent B-tree index usage or force casting the column. Always bind parameters with the exact column type!
- **`UNION` / `CASE` / `COALESCE` / `VALUES` common-type resolution:**
  - All branches must resolve to a single common type. If all branches are untyped literals (`SELECT 'a' UNION SELECT 'b'`), PostgreSQL defaults to `text`.
  - Mix of `NULL` and typed values resolves to the typed value; all-`NULL` columns in a `VALUES` list or `UNION` resolve to `text`, which can fail downstream when joined against `uuid` or `bigint`:
    ```sql
    -- Explicit cast on first row of VALUES avoids 'text' fallback
    SELECT * FROM (VALUES (NULL::uuid, 'pending'::text)) AS v(id, status);
    ```
- **Short-circuiting is NOT guaranteed in `AND`/`OR`:** The planner may reorder `WHERE` clauses by cost. Never rely on `WHERE y <> 0 AND x / y > 1` to avoid division by zero—use `CASE WHEN y <> 0 THEN x / y > 1 ELSE false END` or `NULLIF(y, 0)`:
  ```sql
  WHERE x / NULLIF(y, 0) > 1
  ```
- **Named function arguments:** Call functions with many optional parameters using `=>` for clarity and forward compatibility:
  ```sql
  SELECT make_timestamptz(year => 2026, month => 12, mday => 14, hour => 9, min => 0, sec => 0, timezone => 'UTC');
  ```
