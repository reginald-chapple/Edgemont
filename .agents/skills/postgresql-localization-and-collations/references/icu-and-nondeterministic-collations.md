# ICU Language Tags & Nondeterministic Collations

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 23.1.5 ICU Locales* and *Ch. 23.2 Collation Support*).

## 1. BCP 47 Language Tags & `-u` Collation Extensions

ICU locales use standardized BCP 47 language tags (`language[-Region][-u-key-value...]`), independent of OS naming conventions.

| Extension Key | Values | Effect |
|---|---|---|
| `ks` (strength) | `level1` | Base characters only (**case-insensitive AND accent-insensitive**: `'cafe' = 'Café'`) |
| `ks` (strength) | `level2` | Base + accents (**case-insensitive, accent-sensitive**: `'abc' = 'ABC'`, `'e' <> 'é'`) |
| `ks` (strength) | `level3` | Case + accent sensitive (default) |
| `kn` (numeric) | `true` (or bare `-kn`) | Natural numeric sorting (`'item2' < 'item10'` instead of `'item10' < 'item2'`) |
| `ka` (alternate) | `shifted` | Ignore punctuation/spaces at primary level (`'co-op' = 'coop'`) |
| `kf` (caseFirst) | `upper` / `lower` | Sort uppercase before lowercase (or vice versa) |

### Common Custom ICU Collations
```sql
-- 1. Case-insensitive (accent-sensitive) — modern replacement for citext!
CREATE COLLATION ci (
    provider = icu,
    locale = 'und-u-ks-level2',
    deterministic = false
);

-- 2. Case- AND accent-insensitive
CREATE COLLATION ci_ai (
    provider = icu,
    locale = 'und-u-ks-level1',
    deterministic = false
);

-- 3. Natural numeric sort (deterministic — keeps full LIKE/regex support!)
CREATE COLLATION natural_sort (
    provider = icu,
    locale = 'en-US-u-kn-true',
    deterministic = true
);
```

- **Validation (`icu_validation_level`):** Controls how PostgreSQL handles unrecognized ICU tags (`DISABLED`, `WARNING` default, or `ERROR`). Set `icu_validation_level = 'error'` in CI/migrations so typos in BCP 47 tags fail fast!

## 2. Nondeterministic Collations (`deterministic = false`)

A **deterministic** collation treats two strings as equal (`=`) **only** if they have identical byte sequences. A **nondeterministic** collation allows distinct byte sequences (like `'Admin'` and `'admin'`, or Unicode NFC `'é'` vs NFD `'e' + U+0301`) to compare equal (`=`, `UNIQUE`, `PRIMARY KEY`, `GROUP BY`, `JOIN`).

```sql
CREATE TABLE users (
    id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email text COLLATE ci NOT NULL UNIQUE
);

-- 'Alice@Example.com' and 'alice@example.com' conflict on UNIQUE and match on =
SELECT * FROM users WHERE email = 'ALICE@EXAMPLE.COM';
```

### Important Caveats of Nondeterministic Collations
1. **Preserve original casing while enforcing uniqueness:** Unlike `lower(email)` unique expression indexes, storing `email text COLLATE ci UNIQUE` preserves the user's original casing AND lets plain `WHERE email = $1` use the B-tree index without wrapping in `lower()`.
2. **Pattern matching & string functions:**
   - Regular expressions (`~`, `~*`) are **not** supported on nondeterministic collations (cast or override with `COLLATE "PG_UNICODE_FAST"` or `COLLATE "C"` when needed).
   - `LIKE` works on nondeterministic collations in modern PostgreSQL, but B-tree prefix optimization (`LIKE 'abc%'`) is **not** available on nondeterministic collations (use `pg_trgm` or a separate deterministic expression index `lower(col) text_pattern_ops` if you need fast prefix `LIKE`).
   - `DISTINCT` / `GROUP BY` picks an arbitrary representative string among equal variants.
3. **Why prefer nondeterministic ICU over `citext`:** `citext` relies on `lower()`, which fails for locale-specific case folding (e.g., German `ß`/`SS`, Turkish `İ`/`i`), cannot express accent-insensitivity, and forces extra casts in client drivers; `text COLLATE ci` remains standard `text` everywhere!
