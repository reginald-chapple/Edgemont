-- =============================================================================
-- Migration 0007: Grounded Research Briefs & Archived Playbook Attachments
-- =============================================================================
-- Bounded Context: `src/research/` (Grounded Playbook Research & Imports)
--
-- Why this schema exists:
--   Playbook steps allow users to run grounded local web searches, auto-fill
--   structured public data, and import pasted notes or uploaded files. Caching
--   validated research briefs keyed by `(market_event_id, scope_key)` avoids
--   redundant outbound lookups, while `research_attachments` records immutable
--   references to UUID-keyed raw files archived in private object storage.
--
-- Key Integrity & Security Invariants:
--   1. At most one cached brief per `(market_event_id, scope_key)` via
--      `uq_research_briefs_event_scope`, updated atomically via
--      `INSERT ... ON CONFLICT DO UPDATE`.
--   2. `sources_json` is strictly a JSON array of validated `http://` or
--      `https://` citations (never `javascript:`, `data:`, or `file:` URIs).
--   3. `research_attachments.object_key` stores traversal-safe UUID-keyed
--      storage paths; raw client filenames are sanitized and stored purely as
--      display metadata.
--   4. All timestamps are UTC Unix epoch seconds (`BIGINT`).
-- =============================================================================

CREATE TABLE research_briefs (
    id               UUID PRIMARY KEY,
    strategy_id      UUID NOT NULL REFERENCES strategies (id) ON DELETE CASCADE,
    market_event_id  UUID NOT NULL REFERENCES market_events (id) ON DELETE CASCADE,
    scope_key        TEXT NOT NULL CHECK (btrim(scope_key) <> ''),
    query_text       TEXT NOT NULL CHECK (btrim(query_text) <> ''),
    summary_text     TEXT NOT NULL CHECK (btrim(summary_text) <> ''),
    suggested_value  TEXT NULL,
    sources_json     JSONB NOT NULL DEFAULT '[]'::jsonb CHECK (
                         jsonb_typeof(sources_json) = 'array'
                     ),
    created_at_epoch BIGINT NOT NULL,
    updated_at_epoch BIGINT NOT NULL,
    CONSTRAINT uq_research_briefs_event_scope UNIQUE (market_event_id, scope_key)
);

CREATE INDEX idx_research_briefs_event_updated
    ON research_briefs (market_event_id, updated_at_epoch DESC);

CREATE TABLE research_attachments (
    id                 UUID PRIMARY KEY,
    strategy_id        UUID NOT NULL REFERENCES strategies (id) ON DELETE CASCADE,
    market_event_id    UUID NOT NULL REFERENCES market_events (id) ON DELETE CASCADE,
    plan_pick_id       UUID NOT NULL REFERENCES strategy_plan_picks (id) ON DELETE CASCADE,
    object_key         TEXT NOT NULL CHECK (btrim(object_key) <> ''),
    original_filename  TEXT NOT NULL CHECK (btrim(original_filename) <> ''),
    content_type       TEXT NOT NULL CHECK (btrim(content_type) <> ''),
    size_bytes         BIGINT NOT NULL CHECK (size_bytes >= 0),
    parsed_values_json JSONB NOT NULL DEFAULT '{}'::jsonb CHECK (
                           jsonb_typeof(parsed_values_json) = 'object'
                       ),
    created_at_epoch   BIGINT NOT NULL
);

CREATE INDEX idx_research_attachments_pick_created
    ON research_attachments (plan_pick_id, created_at_epoch DESC);
