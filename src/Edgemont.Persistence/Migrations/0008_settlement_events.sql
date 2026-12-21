-- =============================================================================
-- Migration 0008: Idempotent Deadline Settlements & Forecast Track Record
-- =============================================================================
-- Bounded Context: `src/settlements/` (Early Sales, Settlements & Track Record)
--
-- Why this schema exists:
--   Completes the closed trading loop by tracking idempotent event-deadline
--   settlements linked to Trading Ledger `PositionLot`s and storing calibrated
--   Playbook forecast accuracy scores (`0..=100` vs. entry market prices).
--
-- Key Integrity & Concurrency Invariants:
--   1. `uq_settlement_events_lot_key` (`UNIQUE (lot_id, settlement_event_key)`)
--      guarantees that clicking "Check Deadlines & Settle" repeatedly or under
--      concurrent requests can NEVER double-stage or double-credit a lot.
--   2. Monetary payout and fee amounts are stored as exact 64-bit integer minor
--      units (`BIGINT`), never floating-point columns.
--   3. `forecast_accuracy_scores` stores one canonical score per settled
--      `playbook_forecasts.id` (`UNIQUE (forecast_id)`) bounded in `[0, 100]`.
-- =============================================================================

CREATE TABLE settlement_events (
    id                        UUID PRIMARY KEY,
    strategy_id               UUID NOT NULL REFERENCES strategies (id) ON DELETE CASCADE,
    lot_id                    UUID NOT NULL REFERENCES ledger_lots (id) ON DELETE CASCADE,
    market_event_id           UUID NOT NULL REFERENCES market_events (id) ON DELETE RESTRICT,
    settlement_event_key      TEXT NOT NULL CHECK (btrim(settlement_event_key) <> ''),
    ledger_tx_id              UUID NOT NULL REFERENCES ledger_transactions (id) ON DELETE RESTRICT,
    resolved_outcome          TEXT NOT NULL CHECK (resolved_outcome IN ('yes', 'no')),
    payout_per_contract_minor BIGINT NOT NULL CHECK (payout_per_contract_minor >= 0),
    settlement_fee_minor      BIGINT NOT NULL DEFAULT 0 CHECK (settlement_fee_minor >= 0),
    status                    TEXT NOT NULL DEFAULT 'staged' CHECK (status IN ('staged', 'confirmed')),
    created_at_epoch          BIGINT NOT NULL,
    confirmed_at_epoch        BIGINT NULL,
    CONSTRAINT uq_settlement_events_lot_key UNIQUE (lot_id, settlement_event_key),
    CONSTRAINT chk_confirmed_settlement_has_timestamp CHECK (
        status <> 'confirmed' OR confirmed_at_epoch IS NOT NULL
    )
);

CREATE INDEX idx_settlement_events_strategy_created
    ON settlement_events (strategy_id, created_at_epoch DESC);

CREATE TABLE forecast_accuracy_scores (
    id                    UUID PRIMARY KEY,
    strategy_id           UUID NOT NULL REFERENCES strategies (id) ON DELETE CASCADE,
    forecast_id           UUID NOT NULL REFERENCES playbook_forecasts (id) ON DELETE CASCADE,
    market_event_id       UUID NOT NULL REFERENCES market_events (id) ON DELETE RESTRICT,
    accuracy_score        DOUBLE PRECISION NOT NULL CHECK (
                              accuracy_score >= 0.0 AND accuracy_score <= 100.0
                          ),
    market_accuracy_score DOUBLE PRECISION NULL CHECK (
                              market_accuracy_score IS NULL
                              OR (market_accuracy_score >= 0.0 AND market_accuracy_score <= 100.0)
                          ),
    settled_option_count  INTEGER NOT NULL CHECK (settled_option_count >= 1),
    correct_calls         INTEGER NOT NULL CHECK (correct_calls >= 0),
    beat_market           BOOLEAN NULL,
    verdict_label         TEXT NOT NULL CHECK (btrim(verdict_label) <> ''),
    settled_summary       TEXT NOT NULL CHECK (btrim(settled_summary) <> ''),
    scored_at_epoch       BIGINT NOT NULL,
    CONSTRAINT uq_forecast_accuracy_scores_forecast UNIQUE (forecast_id)
);

CREATE INDEX idx_forecast_accuracy_scores_strategy_scored
    ON forecast_accuracy_scores (strategy_id, scored_at_epoch DESC);
