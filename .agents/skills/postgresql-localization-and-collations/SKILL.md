---
name: postgresql-localization-and-collations
description: >-
  Guides PostgreSQL 19 encoding, locale providers, ICU collations,
  nondeterministic case/accent-insensitive collations, and collation-version
  upgrade safety: UTF-8 and PG 19 removal of MULE_INTERNAL, builtin C.UTF-8 /
  PG_UNICODE_FAST vs ICU vs libc providers, BCP 47 language tags (-u-ks-level2,
  -kn) replacing citext, LIKE/regex limits on nondeterministic collations,
  glibc/libicu OS-upgrade B-tree corruption & REFRESH VERSION, and PG 19
  FTS/pg_trgm locale-provider reindex rules. Use when choosing encodings,
  designing collations, or upgrading OS/ICU/PostgreSQL versions.
---

# PostgreSQL 19 Localization, Encodings & Collations

Authoritative encoding, locale-provider, ICU collation, and version-drift guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 23 Localization*, *Appendix E.1 Release 19*, and *Part VI `CREATE COLLATION` / `ALTER COLLATION`*).

> **Scope Distinction:** Use **`postgresql-localization-and-collations`** for database encodings, `builtin`/`icu`/`libc` locale providers, ICU BCP 47 & nondeterministic collations, and collation-version index corruption prevention. Use **`postgresql-indexing-and-search`** for `text_pattern_ops`, FTS dictionaries (`unaccent`), and `pg_trgm`; **`postgresql-data-types-and-json`** for `text` vs `varchar`/`citext`; and **`postgresql-19-migration-and-whats-new`** for full `pg_upgrade` checklists.

## High-Priority Localization & Collation Rules

### 1. Always Use `UTF8` and Prefer `builtin` or `icu` Over `libc` (Ch. 23.1, 23.3)
- **Standardize on `ENCODING 'UTF8'`:** Supports all Unicode characters and all modern locale providers. In **PostgreSQL 19**, legacy `MULE_INTERNAL` encoding has been removed.
- **Avoid `libc` as a database default on Linux/cross-platform deployments:** `libc` collation sort orders change across OS upgrades (e.g., `glibc 2.28` -> `2.31+`) and differ between macOS, Linux, and Windows—silently corrupting B-tree indexes across streaming replicas or OS upgrades!
- **Choose between `builtin` and `icu` deliberately:**
  - **`builtin` (`PG_UNICODE_FAST` or `C.UTF-8`):** Zero external library dependencies, fastest possible code-point sorting, 100% immune to OS/ICU library drift, and `PG_UNICODE_FAST` provides full Unicode case mapping (`upper`/`lower`) and standard Unicode regex classes. Ideal default for database-wide collation, paired with per-column or per-query ICU `COLLATE` only where natural-language sorting is needed!
  - **`icu`:** OS-independent natural-language sorting and BCP 47 customization (`fr-CA`, `de-DE`, numeric sorting, case/accent insensitivity). Tracks ICU library version explicitly via `collversion`.

### 2. Nondeterministic ICU Collations Over `citext` (Ch. 23.2)
- **Replace legacy `citext` with nondeterministic ICU collations for case- or accent-insensitive equality/uniqueness:**
  ```sql
  CREATE COLLATION case_insensitive (
      provider = icu,
      locale = 'und-u-ks-level2',
      deterministic = false
  );
  ```
- **Know the limitations of nondeterministic collations:** Pattern-matching operators (`LIKE`, `ILIKE`, `~` regex, `substring`) have restrictions or reduced indexability on nondeterministic collations; verify operator support before applying them to columns queried with `LIKE`.

### 3. Prevent Silent Index Corruption on OS / ICU / PG 19 Upgrades (Ch. 23.2.2)
- **Never silence collation version mismatch warnings without reindexing:** When PostgreSQL warns `collation "..." has a version mismatch`, B-tree indexes on text columns using that collation may already be out of order (causing missed rows or duplicate unique entries!). Always `REINDEX` affected indexes **first**, then run `ALTER COLLATION ... REFRESH VERSION` (or `ALTER DATABASE ... REFRESH COLLATION VERSION`).
- **PG 19 FTS/`pg_trgm` locale-provider change:** FTS and `pg_trgm` now classify characters using the database's configured locale provider (`icu`/`builtin`/`libc`) rather than always `libc`—reindex FTS/`pg_trgm` indexes and recompute stored `tsvector`s after `pg_upgrade` on non-libc databases.

## Quick Inspection SQL

```sql
-- 1. Check current database encoding, locale provider, and collation version
SELECT datname, pg_encoding_to_char(encoding) AS encoding,
       datlocprovider, datlocale, datcollate, datcollversion
FROM pg_database
WHERE datname = current_database();

-- 2. Detect collations whose recorded version differs from the currently installed OS/ICU library
SELECT collname, collprovider, collversion, pg_collation_actual_version(oid) AS actual_version
FROM pg_collation
WHERE collversion IS NOT NULL
  AND collversion <> pg_collation_actual_version(oid);
```

## References
- [Encodings & Locale Providers (`builtin` `PG_UNICODE_FAST`/`C.UTF-8` vs `icu` vs `libc`)](./references/locale-providers-and-encoding.md) — Choosing database defaults, `PG_UNICODE_FAST` vs `C.UTF-8`, `client_encoding`, and PG 19 `MULE_INTERNAL` removal.
- [ICU Language Tags & Nondeterministic Collations](./references/icu-and-nondeterministic-collations.md) — BCP 47 `-u` keys (`ks-level1`/`level2`, `kn`, `kf`), replacing `citext`, `icu_validation_level`, and `LIKE`/regex/index caveats.
- [Collation Version Drift, OS Upgrades & Reindexing Procedures](./references/collation-version-drift-and-upgrades.md) — Detecting version mismatches, safe `REINDEX CONCURRENTLY` + `REFRESH VERSION` runbook, streaming replica hazards, and PG 19 FTS/`pg_trgm` rules.
