# Core Scalar, Numeric, Temporal, UUID & Network Types

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 8.1–8.12, 8.18–8.19*, *Appendix B*, and *Appendix E.1 Release 19*).

## 1. Numeric & Monetary Types

| Type | Size | Exact? | Guidance |
|---|---|---|---|
| `smallint` (`int2`) | 2 bytes | Yes | Compact counters/enums (-32,768..32,767) |
| `integer` (`int4`) | 4 bytes | Yes | General counters; avoid for fast-growing PKs (overflows at 2.1B) |
| `bigint` (`int8`) | 8 bytes | Yes | Default for surrogate PKs, timestamps/durations, and integer minor-unit currency |
| `numeric(p, s)` / `numeric` | Variable | Yes | Exact decimal math (tax rates, FX rates, quantities); slower than `int8`/`float8` |
| `double precision` (`float8`) | 8 bytes | No (IEEE 754) | Scientific measurements, coordinates, ML scores; never money |
| `money` | 8 bytes | Yes (fixed scale) | **Avoid:** formatting & decimal places depend on `lc_monetary`; no currency code |

- **`numeric` special values:** Supports `'NaN'`, `'Infinity'`, and `'-Infinity'`! If arithmetic columns must be finite, add `CHECK (isfinite(col))` (or `CHECK (col >= 0 AND col < 'Infinity')`).
- **Division truncation:** `5 / 2` with integers yields `2`; cast at least one operand (`5.0 / 2` or `5::numeric / 2`) for fractional results.

## 2. Character & Binary Types

- **`text` vs. `varchar(n)` vs. `char(n)`:**
  - `text` and `varchar` have identical internal representation (`varlena` + TOAST compression/out-of-line storage beyond ~2 KB).
  - Prefer `text` + an explicit `CHECK (char_length(col) <= 255)` constraint—changing the limit later is a non-rewriting constraint swap instead of `ALTER COLUMN TYPE`.
  - **Never use `char(n)` (`character(n)`):** Pads with trailing spaces that are silently ignored in some comparisons but significant in `LIKE`/regexes and client drivers.
- **`bytea` & PG 19 encodings:**
  - `encode(data, format)` and `decode(text, format)` support `'base64'`, `'hex'`, `'escape'`, and in **PostgreSQL 19**:
    - `'base64url'` (URL-safe RFC 4648 without `+`/`/`)
    - `'base32hex'` (RFC 4648 extended hex alphabet—preserves lexicographic sort order unlike standard base32!)

## 3. Date/Time Types & Timezones (Ch. 8.5, Appendix B)

| Type | Size | Meaning | Use Case |
|---|---|---|---|
| `timestamptz` | 8 bytes | Instant in time (UTC microseconds internally) | Audit logs, `created_at`, bookings, expirations (default choice!) |
| `timestamp` | 8 bytes | Local civil date+time with no timezone | Recurring wall-clock schedules paired with an IANA timezone column (`'America/Los_Angeles'`) |
| `date` | 4 bytes | Calendar date (`YYYY-MM-DD`) | Birthdays, billing dates, `daterange` periods |
| `time` | 8 bytes | Time of day without date | Store opening hours (avoid `timetz`—ambiguous across DST) |
| `interval` | 16 bytes | `(months, days, microseconds)` | Calendar-aware durations (`'1 month'`, `'30 minutes'`) |

- **`AT TIME ZONE` duality:**
  - `timestamptz AT TIME ZONE 'UTC'` -> returns `timestamp` (wall clock in UTC).
  - `timestamp AT TIME ZONE 'America/New_York'` -> interprets wall clock in NY and returns `timestamptz` (UTC instant).
- **`interval` comparison trap:** `'1 month'::interval` and `'30 days'::interval` are distinct internally (`months=1` vs `days=30`), though `=` treats `'1 day'` and `'24 hours'` as equal while `'1 day'` crosses DST differently when added to a `timestamptz`!
- **PG 19 `random(min, max)`:** Now supports `date`, `timestamp`, and `timestamptz` ranges directly for generating test fixtures.

## 4. UUIDs (Ch. 8.12, Ch. 9.15)

- **Built-in generators:**
  - `uuidv7()` (and `uuidv7(shift interval)`): RFC 9562 time-ordered UUIDv7—monotonically increasing, dramatically reducing B-tree page splits and WAL bloat compared to random UUIDv4!
  - `gen_random_uuid()` / `uuidv4()`: RFC 9562 random UUIDv4—use for unguessable external tokens/secrets where embedding a creation timestamp is undesirable.
  - `uuid_extract_timestamp(uuid)` & `uuid_extract_version(uuid)`: Extract creation time/version from UUIDv1/v7.
- **PG 19 `uuid <-> bytea` casts:** Directly cast 16-byte binary payloads to/from `uuid`:
  ```sql
  SELECT encode('1ea3d64c-bc40-4cc3-84bb-6b11ee31e5c2'::uuid::bytea, 'base64url');
  SELECT decode('HqPWTLxATMOEu2sR7jHlwg==', 'base64')::uuid;
  ```

## 5. Network, Enum, Domain & OID Types

- **Network types (`inet`, `cidr`, `macaddr`, `macaddr8`):**
  - `inet` stores host address + optional subnet mask (`192.168.1.5/24`); `cidr` enforces zero host bits (`192.168.1.0/24`).
  - **PG 19 breaking change:** The default GiST operator class for `inet`/`cidr` changed from `btree_gist` to built-in `GiST` (`inet_ops`), because `btree_gist`'s `inet`/`cidr` opclasses could silently drop matching rows. Drop/recreate any `btree_gist` indexes on `inet`/`cidr` before upgrading to PG 19.
- **Enumerated types (`CREATE TYPE status AS ENUM (...)`) vs. Lookup Tables:**
  - Enums are compact (4 bytes) and ordered, and `ALTER TYPE ... ADD VALUE` is non-blocking.
  - **Limitation:** You cannot `DROP` an enum value without recreating the type. Use a lookup table (or `text` + `CHECK`) when values change frequently or carry metadata.
- **`DOMAIN` types:** Reusable `base_type + CHECK` constraints (e.g., `CREATE DOMAIN email_addr AS text CHECK (VALUE ~ '^[^@]+@[^@]+$');`). Keep domain `CHECK`s simple and immutable; `ALTER DOMAIN ... ADD CONSTRAINT` scans all tables using that domain.
- **Object Identifiers (PG 19):** `oid` (32-bit), `oid8` (new 64-bit unsigned in PG 19), and `reg*` alias types (`regclass`, `regtype`, `regproc`, `regrole`, and PG 19 `regdatabase`).
- **PG 19 `tid_block(tid)` / `tid_offset(tid)`:** Extract physical block number and tuple offset from `ctid` values cleanly for diagnostics.
