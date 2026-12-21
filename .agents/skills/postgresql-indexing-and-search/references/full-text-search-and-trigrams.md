# Full-Text Search (`tsvector`/`tsquery`), `unaccent` & `pg_trgm`

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 12 Full Text Search*, *Appendix E.1 Release 19*, and *Appendix F `pg_trgm`/`unaccent`/`fuzzystrmatch`*).

## 1. Full-Text Search Architecture (`tsvector` + `GIN`)

Store precomputed `tsvector` documents in a `STORED` generated column (must be `STORED` to be GIN-indexed; specify the text-search config explicitly so the expression is `IMMUTABLE`):

```sql
CREATE TABLE docs (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    title      text NOT NULL,
    body       text NOT NULL,
    search_vec tsvector GENERATED ALWAYS AS (
        setweight(to_tsvector('english', coalesce(title, '')), 'A') ||
        setweight(to_tsvector('english', coalesce(body, '')),  'B')
    ) STORED
);

CREATE INDEX idx_docs_search_gin ON docs USING gin (search_vec);
```

- **Why explicit `'english'` (regconfig) is mandatory:** One-argument `to_tsvector(text)` depends on the session GUC `default_text_search_config` and is therefore `STABLE`, not `IMMUTABLE`—it cannot be used in generated columns or expression indexes!
- **GIN vs. GiST for FTS (Ch. 12.9):**
  - **GIN (default choice):** ~3× faster lookups, exact (no lossy recheck for standard lexeme queries), slower writes.
  - **GiST:** Faster writes, lossy (must recheck heap rows—causes heavy I/O on large result sets), smaller on some corpora.

## 2. Query Parsing, Ranking & Snippets

| Parser Function | Use Case | Safety on Raw User Input |
|---|---|---|
| `websearch_to_tsquery('english', q)` | Google-style search boxes (`"exact phrase" OR foo -bar`) | **100% safe** (never raises syntax error) |
| `plainto_tsquery('english', q)` | Simple AND of all words | **100% safe** |
| `phraseto_tsquery('english', q)` | Exact adjacent phrase (`<->`) | **100% safe** |
| `to_tsquery('english', q)` | Programmatic boolean/proximity queries (`'pg' <-> '19' & !'beta'`) | **Throws** on malformed input |

```sql
WITH q AS (SELECT websearch_to_tsquery('english', $1) AS query)
SELECT d.id,
       d.title,
       ts_rank_cd(d.search_vec, q.query, 32) AS rank,
       ts_headline('english', d.body, q.query, 'MaxWords=35, MinWords=15, MaxFragments=2') AS snippet
FROM docs d, q
WHERE d.search_vec @@ q.query
ORDER BY rank DESC
LIMIT 20;
```
- **Performance rule for `ts_headline()`:** `ts_headline` re-parses the original document text—**never** call it before `LIMIT`! Wrap the top-N selection in a subquery/CTE and compute `ts_headline` only on the final 10–20 rows.
- **`ts_rank` vs. `ts_rank_cd`:** `ts_rank` scores lexeme frequency + weights (`A`=1.0, `B`=0.4, `C`=0.2, `D`=0.1); `ts_rank_cd` also rewards cover density (proximity of matching terms). Normalization bit `32` maps scores into `[0, 1)`.
- **Debugging dictionaries:** Inspect tokenization with `SELECT alias, description, token, lexemes FROM ts_debug('english', 'PostgreSQL 19 indexing');`.

## 3. Accent-Insensitive FTS (`unaccent`)

```sql
CREATE EXTENSION IF NOT EXISTS unaccent;

CREATE TEXT SEARCH CONFIGURATION english_unaccent (COPY = english);
ALTER TEXT SEARCH CONFIGURATION english_unaccent
    ALTER MAPPING FOR hword, hword_part, word
    WITH unaccent, english_stem;
```
Now `to_tsvector('english_unaccent', 'Café résumé')` matches `websearch_to_tsquery('english_unaccent', 'cafe resume')` cleanly inside a `STORED` generated column.

## 4. Substring & Fuzzy Search with `pg_trgm` (Appendix F.37)

```sql
CREATE EXTENSION IF NOT EXISTS pg_trgm;

-- Accelerates LIKE '%sub%', ILIKE '%sub%', ~ regex, %, <%, and <-> kNN ordering
CREATE INDEX idx_products_name_trgm ON products USING gin (name gin_trgm_ops);
```
- **`gin_trgm_ops` vs. `gist_trgm_ops`:**
  - `gin_trgm_ops`: Faster for `LIKE`/`ILIKE` and `%` similarity filtering.
  - `gist_trgm_ops` (with optional `siglen=256`): Supports fast `ORDER BY name <-> $1 LIMIT 10` kNN nearest-neighbor ranking!
- **Operators:**
  - `a % b` (similarity >= `pg_trgm.similarity_threshold`, default `0.3`)
  - `a <% b` (word similarity >= `pg_trgm.word_similarity_threshold`, default `0.6`—great for matching a short query inside a long title)
  - `a <<% b` (strict word similarity)
- **Short-string caveat:** Trigrams require at least 3 characters; 1–2 character `LIKE '%a%'` queries fall back to sequential scan.

## 5. PG 19 Locale-Provider Breaking Change (FTS, `pg_trgm`, `fuzzystrmatch`)

In **PostgreSQL 19**:
- Full-text search and `pg_trgm` now classify characters using the **database's configured locale provider** (e.g., `ICU` or `builtin`) instead of always calling `libc`.
- `fuzzystrmatch` functions (`dmetaphone`/`dmetaphone_alt`) now uppercase using the database's default collation, while `soundex`/`metaphone`/`difference` treat only ASCII letters as letters.
- **Upgrade action:** When upgrading to PG 19 via `pg_upgrade` on databases using a non-`libc` locale provider (especially when `LC_CTYPE = C`), **reindex all FTS, `pg_trgm`, and `fuzzystrmatch` indexes and recompute any stored `tsvector` columns**.
