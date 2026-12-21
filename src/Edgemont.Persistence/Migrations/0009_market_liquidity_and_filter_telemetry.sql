-- =============================================================================
-- Migration: 0009_market_liquidity_and_filter_telemetry.sql
-- Bounded Context: Scoped Market Event Ingestion & Pre-Plan Markets Filter (`src/market_events/`)
-- Purpose:
--   Extends `market_events` with indexed scalar columns for effective resolution
--   windowing (`effective_resolution_at`, preferring venue `expected_expiration_time`
--   and `strike_date` over settlement-dispute-buffered `close_time`), 24-hour
--   notional volume, open interest, and top-of-book executable dollar depth in
--   exact integer minor units (cents).
--
-- Integrity & Concurrency Invariants:
--   1. Lock-safe online DDL: `SET LOCAL lock_timeout = '5s'` bounds lock wait time,
--      and adding nullable / constant-default `BIGINT` columns in PostgreSQL 19 is
--      metadata-only without rewriting existing heap pages.
--   2. Exact non-negative minor-unit bounds: `CHECK` constraints enforce
--      `total_volume_24h_cents >= 0`, `total_open_interest_cents >= 0`, and
--      `max_top_book_depth_cents >= 0` (no binary floating-point drift).
--   3. Strategy-scoped resolution & liquidity index: B-tree index on
--      `(matched_domain, status, effective_resolution_at ASC NULLS LAST, max_top_book_depth_cents DESC)`
--      accelerates multi-category + target-date pre-filtering and liquidity ranking.
-- =============================================================================

SET LOCAL lock_timeout = '5s';

ALTER TABLE market_events
    ADD COLUMN effective_resolution_at TIMESTAMPTZ NULL,
    ADD COLUMN total_volume_24h_cents BIGINT NOT NULL DEFAULT 0
        CONSTRAINT market_events_volume_24h_non_neg_check
        CHECK (total_volume_24h_cents >= 0),
    ADD COLUMN total_open_interest_cents BIGINT NOT NULL DEFAULT 0
        CONSTRAINT market_events_open_interest_non_neg_check
        CHECK (total_open_interest_cents >= 0),
    ADD COLUMN max_top_book_depth_cents BIGINT NOT NULL DEFAULT 0
        CONSTRAINT market_events_top_book_depth_non_neg_check
        CHECK (max_top_book_depth_cents >= 0);

UPDATE market_events
   SET effective_resolution_at = earliest_close_at
 WHERE effective_resolution_at IS NULL
   AND earliest_close_at IS NOT NULL;

CREATE INDEX market_events_domain_status_resolution_idx
    ON market_events (
        matched_domain,
        status,
        effective_resolution_at ASC NULLS LAST,
        max_top_book_depth_cents DESC
    );
