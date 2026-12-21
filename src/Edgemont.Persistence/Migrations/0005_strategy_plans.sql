-- =============================================================================
-- Migration 0005: Macro Strategy Goal Plans, Revisions, and Pick Envelopes
-- =============================================================================
-- Bounded Context: `src/planning/` (Macro Strategy Goal Planner)
--
-- Why this schema exists:
--   A Strategy Goal Plan selects a focused, diversified shortlist of eligible
--   Market Events (without picking directional Yes/No options) and divides the
--   Strategy's live `Available Cash` into exact minor-unit per-event budget
--   envelopes. Every solver output is stored first as an unapproved
--   `draft_recommendation` and transitions to `active` only after explicit
--   human approval (`approved_by_id > 0`).
--
-- Key Integrity & Concurrency Invariants:
--   1. At most one `active` Plan per Strategy at any instant, enforced by the
--      partial unique index `uq_strategy_plans_one_active_per_strategy`.
--   2. An `active` Plan MUST carry an explicit non-zero `approved_by_id` and
--      `approved_at_epoch` timestamp.
--   3. `total_allocated_minor` can NEVER exceed `available_cash_snapshot_minor`
--      (`Protected Reserve` is never part of deployable cash).
--   4. Duplicate event recommendations are forbidden at the database layer via
--      BOTH `UNIQUE (plan_id, market_event_id)` and
--      `UNIQUE (plan_id, normalized_event_ticker)` — reinforcing the domain's
--      pre-processing deduplication pass.
--   5. `strategy_plan_revisions` is append-only: historical revisions cannot
--      be mutated via `UPDATE` (enforced by trigger).
--   6. All monetary amounts are stored as exact 64-bit integer minor units
--      (`BIGINT`) paired with 3-letter ISO-4217 currency codes.
-- =============================================================================

CREATE TABLE strategy_plans (
    id                            UUID PRIMARY KEY,
    strategy_id                   UUID NOT NULL REFERENCES strategies (id) ON DELETE CASCADE,
    status                        TEXT NOT NULL CHECK (
                                      status IN (
                                          'draft_recommendation',
                                          'active',
                                          'superseded',
                                          'completed'
                                      )
                                  ),
    chosen_posture                TEXT NOT NULL CHECK (
                                      chosen_posture IN (
                                          'cautious_reserve_first',
                                          'balanced_goal_path',
                                          'active_pace'
                                      )
                                  ),
    currency                      TEXT NOT NULL DEFAULT 'USD' CHECK (currency ~ '^[A-Z]{3}$'),
    available_cash_snapshot_minor BIGINT NOT NULL CHECK (available_cash_snapshot_minor >= 0),
    total_allocated_minor         BIGINT NOT NULL CHECK (
                                      total_allocated_minor >= 0
                                      AND total_allocated_minor <= available_cash_snapshot_minor
                                  ),
    remaining_goal_snapshot_minor BIGINT NOT NULL CHECK (remaining_goal_snapshot_minor >= 0),
    expected_gain_low_minor       BIGINT NOT NULL CHECK (expected_gain_low_minor >= 0),
    expected_gain_high_minor      BIGINT NOT NULL CHECK (expected_gain_high_minor >= expected_gain_low_minor),
    goal_pace_status              TEXT NOT NULL CHECK (
                                      goal_pace_status IN (
                                          'on_track',
                                          'step_one_advisory',
                                          'no_deployable_cash'
                                      )
                                  ),
    goal_pace_summary             TEXT NOT NULL CHECK (btrim(goal_pace_summary) <> ''),
    posture_comparisons_json      JSONB NOT NULL DEFAULT '[]'::jsonb CHECK (
                                      jsonb_typeof(posture_comparisons_json) = 'array'
                                  ),
    revision_count                INTEGER NOT NULL DEFAULT 1 CHECK (revision_count >= 1),
    approved_by_id                BIGINT NULL CHECK (approved_by_id IS NULL OR approved_by_id > 0),
    approved_at_epoch             BIGINT NULL,
    created_at_epoch              BIGINT NOT NULL,
    updated_at_epoch              BIGINT NOT NULL,
    CONSTRAINT chk_active_plan_requires_approval CHECK (
        status <> 'active'
        OR (approved_by_id IS NOT NULL AND approved_at_epoch IS NOT NULL)
    )
);

CREATE UNIQUE INDEX uq_strategy_plans_one_active_per_strategy
    ON strategy_plans (strategy_id)
    WHERE status = 'active';

CREATE INDEX idx_strategy_plans_strategy_created
    ON strategy_plans (strategy_id, created_at_epoch DESC);

CREATE TABLE strategy_plan_revisions (
    id                 UUID PRIMARY KEY,
    plan_id            UUID NOT NULL REFERENCES strategy_plans (id) ON DELETE CASCADE,
    revision_number    INTEGER NOT NULL CHECK (revision_number >= 0),
    parent_revision_id UUID NULL REFERENCES strategy_plan_revisions (id) ON DELETE RESTRICT,
    trigger_reason     TEXT NOT NULL CHECK (btrim(trigger_reason) <> ''),
    snapshot_json      JSONB NOT NULL CHECK (jsonb_typeof(snapshot_json) = 'object'),
    created_at_epoch   BIGINT NOT NULL,
    CONSTRAINT uq_strategy_plan_revisions_number UNIQUE (plan_id, revision_number)
);

CREATE INDEX idx_strategy_plan_revisions_plan_num
    ON strategy_plan_revisions (plan_id, revision_number ASC);

CREATE OR REPLACE FUNCTION forbid_strategy_plan_revision_update()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'strategy_plan_revisions rows are immutable and cannot be updated'
        USING ERRCODE = 'restrict_violation';
END;
$$;

CREATE TRIGGER trg_strategy_plan_revisions_immutable
    BEFORE UPDATE ON strategy_plan_revisions
    FOR EACH ROW
    EXECUTE FUNCTION forbid_strategy_plan_revision_update();

CREATE TABLE strategy_plan_picks (
    id                       UUID PRIMARY KEY,
    plan_id                  UUID NOT NULL REFERENCES strategy_plans (id) ON DELETE CASCADE,
    market_event_id          UUID NOT NULL REFERENCES market_events (id) ON DELETE RESTRICT,
    normalized_event_ticker  TEXT NOT NULL CHECK (
                                 btrim(normalized_event_ticker) <> ''
                                 AND normalized_event_ticker = upper(btrim(normalized_event_ticker))
                             ),
    event_ticker             TEXT NOT NULL CHECK (btrim(event_ticker) <> ''),
    event_title              TEXT NOT NULL CHECK (btrim(event_title) <> ''),
    venue                    TEXT NOT NULL CHECK (venue IN ('kalshi', 'polymarket')),
    domain_category          TEXT NOT NULL CHECK (btrim(domain_category) <> ''),
    archetype_slug           TEXT NOT NULL CHECK (btrim(archetype_slug) <> ''),
    series_ticker            TEXT NOT NULL DEFAULT '',
    close_at_epoch           BIGINT NULL,
    allocated_envelope_minor BIGINT NOT NULL CHECK (allocated_envelope_minor > 0),
    remaining_envelope_minor BIGINT NOT NULL CHECK (
                                 remaining_envelope_minor >= 0
                                 AND remaining_envelope_minor <= allocated_envelope_minor
                             ),
    research_priority_rank   INTEGER NOT NULL CHECK (research_priority_rank >= 1),
    research_priority_label  TEXT NOT NULL CHECK (btrim(research_priority_label) <> ''),
    selection_reason         TEXT NOT NULL CHECK (btrim(selection_reason) <> ''),
    status                   TEXT NOT NULL DEFAULT 'pending_playbook' CHECK (
                                 status IN (
                                     'pending_playbook',
                                     'entered',
                                     'skipped',
                                     'settled'
                                 )
                             ),
    created_at_epoch         BIGINT NOT NULL,
    updated_at_epoch         BIGINT NOT NULL,
    CONSTRAINT uq_strategy_plan_picks_event UNIQUE (plan_id, market_event_id),
    CONSTRAINT uq_strategy_plan_picks_ticker UNIQUE (plan_id, normalized_event_ticker),
    CONSTRAINT uq_strategy_plan_picks_rank UNIQUE (plan_id, research_priority_rank)
);

CREATE INDEX idx_strategy_plan_picks_plan_rank
    ON strategy_plan_picks (plan_id, research_priority_rank ASC);
