-- =============================================================================
-- Migration: 0004_market_events.sql
-- Bounded Context: Scoped Market Event Ingestion & Archetype Matching (`src/market_events/`)
-- Purpose:
--   Persists prediction-market events synced from external venues (`kalshi`,
--   `polymarket`) along with their child market snapshots (`jsonb`), automatic
--   14-archetype classification, optional manual forecast-style override,
--   pre-Playbook microstructure diagnostics (`jsonb`), and stored full-text
--   search index (`tsvector`).
--
-- Integrity & Concurrency Invariants:
--   1. Venue deduplication: `UNIQUE (venue, normalized_event_ticker)` prevents
--      duplicate event rows across repeated sync batches and enables atomic
--      PostgreSQL 19 `INSERT ... ON CONFLICT (venue, normalized_event_ticker)
--      DO UPDATE ... RETURNING` upserts while preserving manual archetype
--      overrides.
--   2. Strict taxonomy validation: `matched_domain` reuses `domain_category_slug`
--      from migration `0001`, and `matched_archetype` / `manual_archetype_override`
--      enforce the exact 14 canonical `ArchetypeSlug` variants.
--   3. Strategy-scoped query acceleration: B-tree index on
--      `(matched_domain, status, earliest_close_at)` serves multi-category +
--      deadline-window filtering (`matched_domain = ANY($1)` and
--      `earliest_close_at <= $2`), and GIN index on `search_vector` accelerates
--      `websearch_to_tsquery('english', ...)` title/series searches safely.
-- =============================================================================

SET LOCAL lock_timeout = '5s';

CREATE TABLE market_events (
    id UUID PRIMARY KEY DEFAULT uuidv7()
        CONSTRAINT market_events_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    venue TEXT NOT NULL
        CONSTRAINT market_events_venue_check
        CHECK (venue IN ('kalshi', 'polymarket')),
    event_ticker TEXT NOT NULL
        CONSTRAINT market_events_event_ticker_check
        CHECK (btrim(event_ticker) <> '' AND char_length(event_ticker) <= 128),
    normalized_event_ticker TEXT NOT NULL
        CONSTRAINT market_events_normalized_ticker_check
        CHECK (normalized_event_ticker = upper(btrim(event_ticker))),
    series_ticker TEXT NOT NULL DEFAULT ''
        CONSTRAINT market_events_series_ticker_check
        CHECK (char_length(series_ticker) <= 128),
    venue_category TEXT NOT NULL DEFAULT ''
        CONSTRAINT market_events_venue_category_check
        CHECK (char_length(venue_category) <= 120),
    title TEXT NOT NULL
        CONSTRAINT market_events_title_check
        CHECK (btrim(title) <> '' AND char_length(title) <= 320),
    sub_title TEXT NOT NULL DEFAULT ''
        CONSTRAINT market_events_sub_title_check
        CHECK (char_length(sub_title) <= 320),
    mutually_exclusive BOOLEAN NOT NULL DEFAULT FALSE,
    status TEXT NOT NULL
        CONSTRAINT market_events_status_check
        CHECK (status IN ('open', 'closed', 'settled')),
    matched_domain domain_category_slug NOT NULL,
    matched_archetype TEXT NOT NULL
        CONSTRAINT market_events_matched_archetype_check
        CHECK (
            matched_archetype IN (
                'sports_h2h',
                'sports_three_way',
                'sports_field',
                'elections_plurality',
                'elections_multistate',
                'elections_choice',
                'macro_policy_ordered',
                'macro_range_ladder',
                'assets_terminal_brackets',
                'assets_barrier_touch',
                'weather_ensemble_extremes',
                'counts_brackets',
                'counts_deadline',
                'counts_competing_risks'
            )
        ),
    manual_archetype_override TEXT NULL
        CONSTRAINT market_events_manual_override_check
        CHECK (
            manual_archetype_override IS NULL
            OR manual_archetype_override IN (
                'sports_h2h',
                'sports_three_way',
                'sports_field',
                'elections_plurality',
                'elections_multistate',
                'elections_choice',
                'macro_policy_ordered',
                'macro_range_ladder',
                'assets_terminal_brackets',
                'assets_barrier_touch',
                'weather_ensemble_extremes',
                'counts_brackets',
                'counts_deadline',
                'counts_competing_risks'
            )
        ),
    match_confidence SMALLINT NOT NULL
        CONSTRAINT market_events_match_confidence_check
        CHECK (match_confidence BETWEEN 0 AND 100),
    match_reason TEXT NOT NULL DEFAULT ''
        CONSTRAINT market_events_match_reason_check
        CHECK (char_length(match_reason) <= 400),
    alternative_matches JSONB NOT NULL DEFAULT '[]'::jsonb
        CONSTRAINT market_events_alternatives_array_check
        CHECK (jsonb_typeof(alternative_matches) = 'array'),
    child_markets JSONB NOT NULL DEFAULT '[]'::jsonb
        CONSTRAINT market_events_child_markets_array_check
        CHECK (jsonb_typeof(child_markets) = 'array'),
    microstructure JSONB NOT NULL DEFAULT '{}'::jsonb
        CONSTRAINT market_events_microstructure_object_check
        CHECK (jsonb_typeof(microstructure) = 'object'),
    earliest_close_at TIMESTAMPTZ NULL,
    latest_close_at TIMESTAMPTZ NULL,
    raw_archive_key TEXT NULL
        CONSTRAINT market_events_raw_archive_key_check
        CHECK (
            raw_archive_key IS NULL
            OR (btrim(raw_archive_key) <> '' AND char_length(raw_archive_key) <= 256)
        ),
    synced_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    search_vector TSVECTOR GENERATED ALWAYS AS (
        setweight(to_tsvector('english', coalesce(title, '')), 'A')
        || setweight(
            to_tsvector(
                'english',
                coalesce(sub_title, '') || ' ' || coalesce(series_ticker, '') || ' ' || coalesce(event_ticker, '')
            ),
            'B'
        )
    ) STORED,
    CONSTRAINT market_events_venue_ticker_key UNIQUE (venue, normalized_event_ticker)
);

CREATE INDEX market_events_domain_status_close_idx
    ON market_events (matched_domain, status, earliest_close_at ASC NULLS LAST);

CREATE INDEX market_events_series_idx
    ON market_events (venue, series_ticker);

CREATE INDEX market_events_search_gin_idx
    ON market_events USING GIN (search_vector);

CREATE TRIGGER market_events_set_updated_at
    BEFORE UPDATE ON market_events
    FOR EACH ROW
    EXECUTE FUNCTION set_row_updated_at();
