# Encodings & Locale Providers (`builtin` vs `icu` vs `libc`)

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 23.1 Locale Support*, *Ch. 23.3 Character Set Support*, and *Appendix E.1 Release 19*).

## 1. Database Character Encoding

- **Always initialize clusters and databases with `UTF8`:**
  ```sql
  CREATE DATABASE app
      ENCODING = 'UTF8'
      LOCALE_PROVIDER = 'builtin'
      BUILTIN_LOCALE = 'PG_UNICODE_FAST'
      TEMPLATE = template0;
  ```
- **Client encoding:** PostgreSQL automatically converts between `server_encoding` (`UTF8`) and `client_encoding` (set via `PGCLIENTENCODING` or `SET client_encoding = 'UTF8'`). Keep both `UTF8` end-to-end to avoid conversion overhead and unrepresentable-character errors.
- **PG 19 removal:** `MULE_INTERNAL` encoding has been removed; dump and restore any legacy `MULE_INTERNAL` databases into `UTF8`.

## 2. Comparing Locale Providers

| Provider | Locales | Sort Order | Case Mapping & Regex | OS / Library Upgrade Risk |
|---|---|---|---|---|
| **`builtin`** | `C`, `C.UTF-8`, `PG_UNICODE_FAST` | Code-point / byte order (fastest!) | `C.UTF-8`: simple case, POSIX regex; **`PG_UNICODE_FAST`**: full Unicode case mapping & Standard Unicode regex | **Zero** (built into PostgreSQL itself!) |
| **`icu`** | BCP 47 tags (`en-US`, `fr-CA`, `und-u-ks-level2`) | Culturally accurate linguistic sorting | Full Unicode via `libicu` | Low–Moderate (tracked per `collversion` when `libicu` upgrades) |
| **`libc`** | OS locale names (`en_US.UTF-8`) | OS-dependent linguistic sorting | OS `LC_CTYPE` | **High** (`glibc` upgrades silently change sort order and break B-tree indexes!) |

### Choosing the Best Default
- **Recommended architecture for most applications:**
  1. Set the **database default** to `LOCALE_PROVIDER = 'builtin'` with **`PG_UNICODE_FAST`** (or `C.UTF-8`).
     - Fastest possible B-tree comparisons and prefix `LIKE 'abc%'` index scans (no `text_pattern_ops` needed!).
     - Zero risk of silent index corruption when upgrading Linux containers or mixing OS versions across streaming replicas.
     - Full Unicode `upper()` / `lower()` / `initcap()` and regex classes with `PG_UNICODE_FAST`.
  2. Apply **ICU collations selectively** at the column or `ORDER BY` level where human-facing linguistic or case-insensitive sorting is actually needed:
     ```sql
     SELECT name FROM contacts ORDER BY name COLLATE "en-US-x-icu";
     ```

## 3. `LC_COLLATE` / `LC_CTYPE` vs. `LOCALE`

- With `libc`, `LC_COLLATE` (sort order) and `LC_CTYPE` (character classification: letters, digits, case) are coupled to OS locales.
- With `icu` and `builtin`, `LOCALE` / `ICU_LOCALE` / `BUILTIN_LOCALE` governs both collation and character classification independently of OS `LC_COLLATE`/`LC_CTYPE`.
- **PostgreSQL 19 update:** Full-text search and `pg_trgm` now respect the database's configured locale provider (`builtin`/`icu`/`libc`) for character classification instead of falling back to `libc`'s `LC_CTYPE`.
