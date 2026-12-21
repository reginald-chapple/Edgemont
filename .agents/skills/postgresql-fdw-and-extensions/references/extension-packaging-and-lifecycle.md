# Extension Packaging, `.control` Files, Upgrade Scripts & PGXS

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 36.17 Packaging Related Objects into an Extension* and *Appendix E.1 Release 19*).

## 1. Anatomy of a PostgreSQL Extension

A minimal extension consists of:
1. **`myext.control`** (metadata):
   ```ini
   comment = 'Domain helpers for X'
   default_version = '1.1'
   module_pathname = '$libdir/myext'
   relocatable = false
   schema = 'myext'
   trusted = false
   requires = 'btree_gist'
   ```
2. **Installation SQL (`myext--1.0.sql`):**
   ```sql
   \echo Use "CREATE EXTENSION myext" to load this file. \quit
   CREATE FUNCTION @extschema@.helper(x int) RETURNS int
       LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE RETURN x + 1;
   ```
3. **Incremental Upgrade Script (`myext--1.0--1.1.sql`):**
   - PostgreSQL automatically chains multi-hop upgrade scripts (`1.0 -> 1.1 -> 1.2`) when running `ALTER EXTENSION myext UPDATE TO '1.2';`.
   - Always ship upgrade scripts alongside new versions so users never have to `DROP EXTENSION`.

## 2. Security & Schema Relocation Rules

- **`trusted = true`:** Permits non-superusers with `CREATE` privilege on the database to run `CREATE EXTENSION`. Only mark an extension `trusted` if it contains zero C functions capable of arbitrary memory/file access and zero `SECURITY DEFINER` privilege-escalation paths.
- **`relocatable = true` vs. `false`:** If `relocatable = false` and functions reference other extension objects, substitute `@extschema@` in SQL scripts (or pin a fixed `schema`).
- **Configuration tables:** If an extension creates a user-editable config table, register it with `SELECT pg_catalog.pg_extension_config_dump('my_config_table', '');` so `pg_dump` preserves its rows!
- **PG 19 `pg_available_extensions.location`:** Both `pg_available_extensions` and `pg_available_extension_versions` now expose the filesystem directory from which each extension is loaded (`extension_control_path`).

## 3. Building with PGXS & PG 19 SQL Extensibility

```makefile
EXTENSION = myext
DATA = myext--1.0.sql myext--1.0--1.1.sql
MODULES = myext
PG_CONFIG = pg_config
PGXS := $(shell $(PG_CONFIG) --pgxs)
include $(PGXS)
```
- **PG 19 `CREATE AGGREGATE ... SUPPORT`:** Custom aggregates can now register a planner **support function** via `CREATE AGGREGATE ... (..., SUPPORT = support_fn)` to optimize aggregate calls (e.g., index-based min/max or constant folding).
- **PG 19 SRF replacement in `FROM`:** Extensions can now replace set-returning functions in `FROM` clauses with equivalent SQL queries via planner support functions.
