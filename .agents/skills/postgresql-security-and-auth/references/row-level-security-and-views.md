# Row-Level Security (RLS) & Security-Invoker Views

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5.10 Row Security Policies* and *Part VI `CREATE POLICY` / `CREATE VIEW`*).

## 1. Core RLS Mechanics

When RLS is enabled on a table (`ALTER TABLE t ENABLE ROW LEVEL SECURITY;`), **default-deny applies**: any non-exempt role sees **zero rows** and cannot insert/update/delete any rows until at least one matching policy permits access.

```sql
ALTER TABLE documents ENABLE ROW LEVEL SECURITY;
-- Optional: also apply RLS to the table owner (still bypassed by SUPERUSER/BYPASSRLS)
ALTER TABLE documents FORCE ROW LEVEL SECURITY;

-- Permissive policy using transaction-scoped session setting
CREATE POLICY doc_owner_isolation ON documents
    AS PERMISSIVE
    FOR ALL
    TO app_rw
    USING (owner_id = nullif(current_setting('app.current_user_id', true), '')::bigint)
    WITH CHECK (owner_id = nullif(current_setting('app.current_user_id', true), '')::bigint);
```

### `USING` vs. `WITH CHECK`
| Command | `USING` Applied? | `WITH CHECK` Applied? |
|---|---|---|
| `SELECT` | Yes (filters visible rows) | No |
| `INSERT` | No (unless `RETURNING` or `ON CONFLICT DO UPDATE/SELECT`!) | Yes (validates inserted row) |
| `UPDATE` | Yes (filters which existing rows can be updated) | Yes (validates resulting row—defaults to `USING` if omitted) |
| `DELETE` | Yes (filters which rows can be deleted) | No |

- **Subtlety:** `INSERT ... RETURNING` and `INSERT ... ON CONFLICT DO UPDATE/SELECT` require the row to satisfy **both** `WITH CHECK` and the `SELECT` `USING` policy!

### `PERMISSIVE` vs. `RESTRICTIVE` Policies
- Multiple **`PERMISSIVE`** policies (default) are combined with **`OR`**—any single permissive policy granting access is enough.
- **`RESTRICTIVE`** policies are combined with **`AND`**—**every** applicable restrictive policy must pass *in addition* to at least one permissive policy!
- Pattern: Use `PERMISSIVE` policies for role capabilities (e.g., "owner can edit" OR "admin can edit") and a `RESTRICTIVE` policy for global hard boundaries (e.g., "row must belong to active organization" AND "account not suspended").

## 2. Critical RLS Pitfalls

1. **Views bypass RLS by default!** A regular view evaluates underlying table privileges and RLS policies as the **view owner**. If the view owner is the table owner (or a superuser), RLS is silently skipped!
   - **Always create views over RLS tables with `security_invoker = true`:**
     ```sql
     CREATE VIEW app.active_documents
     WITH (security_invoker = true, security_barrier = true) AS
     SELECT id, owner_id, title FROM app.documents WHERE archived_at IS NULL;
     ```
2. **Side-channel leakage via leaky operators:** A user can supply `WHERE 1 / (CASE WHEN secret = 'x' THEN 0 ELSE 1 END) = 1`—RLS policies automatically act as security barriers (evaluated before non-`LEAKPROOF` user predicates), so mark custom helper functions `LEAKPROOF` **only** if they can never throw errors or reveal inputs.
3. **Transaction-pool safety (`SET LOCAL`):** With connection poolers (PgBouncer transaction mode), always set context via `SET LOCAL app.current_user_id = '...'` (or `SELECT set_config('app.current_user_id', $1, true);`) inside the transaction so settings never leak across requests!
4. **Performance & indexing:** Every RLS `USING` expression is appended to every query's `WHERE` clause.
   - Always index the RLS filter column (e.g., `(owner_id, created_at DESC)`).
   - Wrap `current_setting(...)` inside a scalar subquery `(SELECT current_setting('app.current_user_id', true)::bigint)` if the planner re-evaluates it per row instead of as a single `InitPlan`.
   - Avoid correlated subqueries inside RLS policies without indexes on the referenced membership table.
