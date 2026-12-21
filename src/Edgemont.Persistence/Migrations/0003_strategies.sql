-- =============================================================================
-- Migration: 0003_strategies.sql
-- Bounded Context: Multi-Category Strategy Hub (`src/strategies/`)
-- Purpose:
--   Establishes persistence for Enver's central `Strategy` Aggregate Root and
--   its normalized multi-category domain scope (`strategy_categories`). Each
--   Strategy defines the operator's selected categories of interest, immutable
--   starting capital baseline, protected reserve floor, target financial goal,
--   per-event maximum budget, risk posture, target deadline date, and lifecycle
--   status—pairing 1-to-1 by `StrategyId` with an isolated double-entry
--   `LedgerBook` provisioned through `LedgerService`.
--
-- Integrity & Concurrency Invariants:
--   1. Exact minor-unit money (`BIGINT` + `currency_code`): all monetary targets
--      (`starting_budget_minor`, `target_reserve_minor`, `financial_goal_minor`,
--      `max_per_event_minor`) are stored as exact 64-bit integer minor units
--      with zero floating-point columns.
--   2. Guardrail bounds enforced in DDL:
--      - `starting_budget_minor > 0`
--      - `target_reserve_minor >= 0`
--      - `financial_goal_minor > starting_budget_minor` AND
--        `financial_goal_minor > target_reserve_minor`
--      - `max_per_event_minor >= 100` (at least 1.00 major unit) AND
--        `max_per_event_minor <= financial_goal_minor`
--   3. Immutable baseline guard (`strategies_immutable_baseline_guard`): once a
--      Strategy and its paired LedgerBook are provisioned, `id`, `currency`,
--      `starting_budget_minor`, and `created_at` cannot be altered.
--   4. Multi-category deduplication & non-emptiness: `strategy_categories` uses
--      composite `PRIMARY KEY (strategy_id, category)` over the canonical
--      `domain_category_slug` domain, and `DEFERRABLE INITIALLY DEFERRED`
--      constraint triggers assert at `COMMIT` that every existing Strategy owns
--      between 1 and 6 categories.
--   5. Lock-safe `search_path` hygiene: every PL/pgSQL trigger function pins
--      `SET search_path = pg_catalog, public`.
-- =============================================================================

SET LOCAL lock_timeout = '5s';

-- -----------------------------------------------------------------------------
-- 1. Strategy Aggregate Root Table
-- -----------------------------------------------------------------------------
CREATE TABLE strategies (
    id UUID PRIMARY KEY DEFAULT uuidv7()
        CONSTRAINT strategies_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    name TEXT NOT NULL
        CONSTRAINT strategies_name_check
        CHECK (btrim(name) <> '' AND char_length(name) <= 100),
    domain_notes TEXT NOT NULL DEFAULT ''
        CONSTRAINT strategies_domain_notes_check
        CHECK (char_length(domain_notes) <= 1200),
    currency currency_code NOT NULL,
    starting_budget_minor BIGINT NOT NULL
        CONSTRAINT strategies_starting_budget_positive_check
        CHECK (starting_budget_minor > 0),
    target_reserve_minor BIGINT NOT NULL
        CONSTRAINT strategies_target_reserve_non_negative_check
        CHECK (target_reserve_minor >= 0),
    financial_goal_minor BIGINT NOT NULL
        CONSTRAINT strategies_financial_goal_above_budget_and_reserve_check
        CHECK (
            financial_goal_minor > starting_budget_minor
            AND financial_goal_minor > target_reserve_minor
        ),
    max_per_event_minor BIGINT NOT NULL
        CONSTRAINT strategies_max_per_event_bounds_check
        CHECK (
            max_per_event_minor >= 100
            AND max_per_event_minor <= financial_goal_minor
        ),
    risk_posture TEXT NOT NULL
        CONSTRAINT strategies_risk_posture_check
        CHECK (risk_posture IN ('conservative', 'moderate', 'aggressive')),
    target_date DATE NOT NULL,
    status TEXT NOT NULL
        CONSTRAINT strategies_status_check
        CHECK (status IN ('active', 'paused', 'goal_reached', 'archived')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX strategies_status_target_date_idx
    ON strategies (status, target_date ASC, created_at DESC);

CREATE TRIGGER strategies_set_updated_at
    BEFORE UPDATE ON strategies
    FOR EACH ROW
    EXECUTE FUNCTION set_row_updated_at();

CREATE OR REPLACE FUNCTION enforce_strategy_immutable_baseline()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    IF OLD.id <> NEW.id
        OR OLD.currency <> NEW.currency
        OR OLD.starting_budget_minor <> NEW.starting_budget_minor
        OR OLD.created_at <> NEW.created_at
    THEN
        RAISE EXCEPTION 'strategy identity, currency, starting budget baseline, and creation timestamp are immutable'
            USING ERRCODE = '23514';
    END IF;

    RETURN NEW;
END;
$$;

CREATE TRIGGER strategies_immutable_baseline_guard
    BEFORE UPDATE ON strategies
    FOR EACH ROW
    EXECUTE FUNCTION enforce_strategy_immutable_baseline();

-- -----------------------------------------------------------------------------
-- 2. Normalized Multi-Category Scope Join Table
-- -----------------------------------------------------------------------------
CREATE TABLE strategy_categories (
    strategy_id UUID NOT NULL
        CONSTRAINT strategy_categories_strategy_fk
        REFERENCES strategies (id)
        ON DELETE CASCADE,
    category domain_category_slug NOT NULL,
    CONSTRAINT strategy_categories_pkey PRIMARY KEY (strategy_id, category)
);

CREATE INDEX strategy_categories_category_idx
    ON strategy_categories (category, strategy_id);

-- -----------------------------------------------------------------------------
-- 3. Deferred Non-Empty Multi-Category Invariant Triggers
-- -----------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION assert_strategy_has_categories(p_strategy_id UUID)
RETURNS VOID
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
DECLARE
    v_strategy_exists BOOLEAN;
    v_category_count BIGINT;
BEGIN
    SELECT EXISTS (
        SELECT 1
          FROM public.strategies
         WHERE id = p_strategy_id
    )
    INTO v_strategy_exists;

    IF NOT v_strategy_exists THEN
        RETURN;
    END IF;

    SELECT COUNT(*)
      INTO v_category_count
      FROM public.strategy_categories
     WHERE strategy_id = p_strategy_id;

    IF v_category_count < 1 OR v_category_count > 6 THEN
        RAISE EXCEPTION 'strategy % must select between 1 and 6 categories (found %)',
            p_strategy_id, v_category_count
            USING ERRCODE = '23514';
    END IF;
END;
$$;

CREATE OR REPLACE FUNCTION verify_strategy_categories_on_strategy_commit_trg()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    PERFORM public.assert_strategy_has_categories(NEW.id);
    RETURN NULL;
END;
$$;

CREATE OR REPLACE FUNCTION verify_strategy_categories_on_join_commit_trg()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    IF TG_OP IN ('INSERT', 'UPDATE') THEN
        PERFORM public.assert_strategy_has_categories(NEW.strategy_id);
    END IF;

    IF TG_OP = 'DELETE'
        OR (TG_OP = 'UPDATE' AND OLD.strategy_id <> NEW.strategy_id)
    THEN
        PERFORM public.assert_strategy_has_categories(OLD.strategy_id);
    END IF;

    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER strategies_non_empty_categories_deferred_check
    AFTER INSERT OR UPDATE ON strategies
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW
    EXECUTE FUNCTION verify_strategy_categories_on_strategy_commit_trg();

CREATE CONSTRAINT TRIGGER strategy_categories_non_empty_deferred_check
    AFTER INSERT OR UPDATE OR DELETE ON strategy_categories
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW
    EXECUTE FUNCTION verify_strategy_categories_on_join_commit_trg();
