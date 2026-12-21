# CTEs, Joins, Grouping Sets, Window Functions & Pagination

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 7 Queries*, *Ch. 9.21–9.22 Aggregates & Window Functions*, and *Appendix E.1 Release 19*).

## 1. Common Table Expressions (`WITH`)

### `MATERIALIZED` vs. `NOT MATERIALIZED`
- **Default behavior:** A non-recursive CTE without side effects that is referenced **once** in the outer query is automatically inlined (`NOT MATERIALIZED`), allowing outer `WHERE` predicates and indexes to push into the CTE. If referenced **more than once**, PostgreSQL materializes it by default.
- **Explicit override:**
  - `WITH cte AS MATERIALIZED (...)` forces a single evaluation into a temporary tuplestore—useful when calling an expensive/volatile function once or preventing an unhelpful join reorder.
  - `WITH cte AS NOT MATERIALIZED (...)` forces inlining even when referenced multiple times, letting each reference use different indexes.

### `WITH RECURSIVE` with `SEARCH` and `CYCLE`
Always guard graphs against infinite cycles using SQL-standard `CYCLE` and control traversal order with `SEARCH DEPTH FIRST` / `SEARCH BREADTH FIRST`:

```sql
WITH RECURSIVE tree AS (
    SELECT id, parent_id, name
    FROM categories
    WHERE parent_id IS NULL
    UNION ALL
    SELECT c.id, c.parent_id, c.name
    FROM categories c
    JOIN tree t ON c.parent_id = t.id
)
SEARCH DEPTH FIRST BY id SET ordercol
CYCLE id SET is_cycle USING path
SELECT id, name, path
FROM tree
WHERE NOT is_cycle
ORDER BY ordercol;
```
- Prefer `UNION ALL` over `UNION` unless deduplication is required (`UNION` hashes/sorts every iteration).

## 2. Joins, `LATERAL` & Anti-Joins

### `LATERAL` (Correlated Set-Returning Subqueries)
`LATERAL` lets a subquery in `FROM` reference columns from preceding `FROM` items—ideal for "top-N per group" queries using an index:

```sql
-- Top 3 most recent orders per customer (uses index on (customer_id, created_at DESC))
SELECT c.id, c.name, o.id AS order_id, o.created_at
FROM customers c
LEFT JOIN LATERAL (
    SELECT id, created_at
    FROM orders
    WHERE customer_id = c.id
    ORDER BY created_at DESC
    LIMIT 3
) o ON true;
```

### `NOT IN` vs. `NOT EXISTS`
- **SQL trap:** `x NOT IN (1, 2, NULL)` evaluates to `UNKNOWN` (never `TRUE`), returning zero rows whenever the subquery yields any `NULL`.
- **PG 19 optimizer note:** PostgreSQL 19 can now convert `NOT IN` into a fast `ANTI JOIN` **only when it can prove neither side can produce `NULL`** (e.g., `NOT NULL` columns). Still prefer `NOT EXISTS` or `LEFT JOIN ... WHERE right.id IS NULL` for clarity and guaranteed null-safety.

## 3. Grouping Sets, `CUBE`, `ROLLUP` & Filtered Aggregates

```sql
SELECT region, category,
       grouping(region, category) AS grp_mask,
       sum(amount_cents) AS total_cents,
       sum(amount_cents) FILTER (WHERE status = 'paid') AS paid_cents
FROM sales
GROUP BY ROLLUP (region, category);
```
- Use `FILTER (WHERE ...)` instead of `CASE WHEN ... THEN ... END` inside aggregates—cleaner, faster, and works with `count(*)`, `array_agg`, and `jsonb_agg`.
- Use `grouping(col1, col2)` to distinguish genuine `NULL` data values from subtotal/grand-total rows.
- **PG 19 improvement:** `GROUP BY` now processes target-list subqueries containing expressions that reference non-subquery columns.

## 4. Window Functions & PG 19 `IGNORE NULLS`

### Frame Clauses & Gotchas
- **Default frame when `ORDER BY` is present:** `RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW` (includes all **peers** with equal `ORDER BY` values!).
- **Common bug with `last_value()`:** With the default frame, `last_value(x) OVER (ORDER BY ts)` only sees up to the current row! Always specify `ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING` for a whole-partition `last_value()`.
- **Frame units:** `ROWS` counts physical rows; `RANGE` groups equal peer values (supports offset intervals like `RANGE BETWEEN INTERVAL '7 days' PRECEDING AND CURRENT ROW`); `GROUPS` counts distinct peer groups.

### `IGNORE NULLS` / `RESPECT NULLS` (New in PG 19)
Supported on `lead()`, `lag()`, `first_value()`, `last_value()`, and `nth_value()`:

```sql
SELECT ts,
       device_id,
       temp_c,
       last_value(temp_c) IGNORE NULLS OVER (
           PARTITION BY device_id
           ORDER BY ts
           ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
       ) AS last_known_temp_c
FROM telemetry;
```

### Shared `WINDOW` Clause
Avoid repeating identical partitions/orderings (PostgreSQL also avoids redundant sorts):
```sql
SELECT id,
       row_number() OVER w AS rn,
       lag(amount) IGNORE NULLS OVER w AS prev_amount
FROM ledger
WINDOW w AS (PARTITION BY account_id ORDER BY posted_at, id);
```

## 5. `DISTINCT ON` & Keyset Pagination

### `DISTINCT ON` (First Row Per Group)
PostgreSQL extension that keeps the first row of each group; the `DISTINCT ON (...)` expressions **must** match the leftmost `ORDER BY` expressions:
```sql
SELECT DISTINCT ON (user_id) user_id, login_at, ip_addr
FROM user_logins
ORDER BY user_id, login_at DESC;
```

### Keyset (Seek) Pagination vs. `OFFSET`
`OFFSET N` forces PostgreSQL to scan and discard `N` rows—degrading linearly as pages deepen and skipping/duplicating rows when concurrent inserts occur. Always paginate large lists with a deterministic tie-breaker key:
```sql
-- Page 1
SELECT id, created_at, title
FROM articles
ORDER BY created_at DESC, id DESC
LIMIT 25;

-- Next page using row-value comparison (uses B-tree index on (created_at DESC, id DESC))
SELECT id, created_at, title
FROM articles
WHERE (created_at, id) < ($last_created_at, $last_id)
ORDER BY created_at DESC, id DESC
LIMIT 25;
```
