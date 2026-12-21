-- =============================================================================
-- Migration 0006: Guided Event Playbook Forecasts & Envelope-Bounded Sizing
-- =============================================================================
-- Bounded Context: `src/playbooks/` (Guided Event Playbooks & Option Sizing)
--
-- Why this schema exists:
--   Once a user approves a Strategy Goal Plan (Migration 0005), each picked
--   event receives an exact minor-unit budget envelope. Opening a pick's
--   Guided Playbook lets the user enter plain-English domain inputs, compute
--   calibrated outcome probabilities, compare them against fee-adjusted market
--   prices, and size whole-contract stakes strictly inside that pick's
--   effective budget envelope `E_k`.
--
-- Key Integrity & Business-Logic Invariants:
--   1. At most one saved Playbook forecast record per `plan_pick_id`
--      (`uq_playbook_forecasts_pick`), updated atomically on recalculation.
--   2. All monetary amounts are stored as exact 64-bit integer minor units
--      (`BIGINT`) paired with 3-letter ISO-4217 currency codes.
--   3. `recommended_total_cost_minor <= effective_envelope_minor` is enforced
--      at the database layer so a forecast recommendation can never exceed its
--      Plan-assigned budget envelope.
--   4. `inputs_json`, `options_json`, and `recommendations_json` enforce strict
--      JSON object/array types for schema integrity.
--   5. Confirmed trades store explicit foreign keys to the Trading Ledger's
--      `ledger_lots` and `ledger_transactions` tables for end-to-end auditability.
-- =============================================================================

CREATE TABLE playbook_forecasts (
    id                           UUID PRIMARY KEY,
    strategy_id                  UUID NOT NULL REFERENCES strategies (id) ON DELETE CASCADE,
    plan_id                      UUID NOT NULL REFERENCES strategy_plans (id) ON DELETE CASCADE,
    plan_pick_id                 UUID NOT NULL REFERENCES strategy_plan_picks (id) ON DELETE CASCADE,
    market_event_id              UUID NOT NULL REFERENCES market_events (id) ON DELETE RESTRICT,
    archetype_slug               TEXT NOT NULL CHECK (btrim(archetype_slug) <> ''),
    currency                     TEXT NOT NULL DEFAULT 'USD' CHECK (currency ~ '^[A-Z]{3}$'),
    inputs_json                  JSONB NOT NULL DEFAULT '{}'::jsonb CHECK (
                                     jsonb_typeof(inputs_json) = 'object'
                                 ),
    options_json                 JSONB NOT NULL DEFAULT '[]'::jsonb CHECK (
                                     jsonb_typeof(options_json) = 'array'
                                 ),
    recommendations_json         JSONB NOT NULL DEFAULT '[]'::jsonb CHECK (
                                     jsonb_typeof(recommendations_json) = 'array'
                                 ),
    margin_adjusted              BOOLEAN NOT NULL DEFAULT FALSE,
    summary_text                 TEXT NOT NULL CHECK (btrim(summary_text) <> ''),
    recommended_action           TEXT NOT NULL CHECK (
                                     recommended_action IN (
                                         'buy_yes',
                                         'buy_no',
                                         'bracket_split',
                                         'watchlist',
                                         'skip'
                                     )
                                 ),
    effective_envelope_minor     BIGINT NOT NULL CHECK (effective_envelope_minor >= 0),
    recommended_ticker           TEXT NULL,
    recommended_side             TEXT NULL CHECK (
                                     recommended_side IS NULL
                                     OR recommended_side IN ('yes', 'no')
                                 ),
    recommended_contracts        INTEGER NOT NULL DEFAULT 0 CHECK (recommended_contracts >= 0),
    recommended_unit_cost_minor  BIGINT NOT NULL DEFAULT 0 CHECK (recommended_unit_cost_minor >= 0),
    recommended_fee_minor        BIGINT NOT NULL DEFAULT 0 CHECK (recommended_fee_minor >= 0),
    recommended_total_cost_minor BIGINT NOT NULL DEFAULT 0 CHECK (
                                     recommended_total_cost_minor >= 0
                                     AND recommended_total_cost_minor <= effective_envelope_minor
                                 ),
    confirmed_lot_id             UUID NULL REFERENCES ledger_lots (id) ON DELETE SET NULL,
    confirmed_tx_id              UUID NULL REFERENCES ledger_transactions (id) ON DELETE SET NULL,
    status                       TEXT NOT NULL DEFAULT 'draft' CHECK (
                                     status IN ('draft', 'confirmed', 'skipped')
                                 ),
    created_at_epoch             BIGINT NOT NULL,
    updated_at_epoch             BIGINT NOT NULL,
    CONSTRAINT uq_playbook_forecasts_pick UNIQUE (plan_pick_id),
    CONSTRAINT chk_confirmed_forecast_has_ledger_links CHECK (
        status <> 'confirmed'
        OR (confirmed_lot_id IS NOT NULL AND confirmed_tx_id IS NOT NULL)
    )
);

CREATE INDEX idx_playbook_forecasts_strategy_updated
    ON playbook_forecasts (strategy_id, updated_at_epoch DESC);

CREATE INDEX idx_playbook_forecasts_event_updated
    ON playbook_forecasts (market_event_id, updated_at_epoch DESC);
