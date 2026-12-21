-- =============================================================================
-- Migration: 0001_shared_extensions_and_types.sql
-- Bounded Context: Shared Kernel (`src/shared/`) & Workspace Bootstrap
-- Purpose:
--   Establishes PostgreSQL 19 baseline type domains, timestamp maintenance
--   triggers, and the single-row `workspace_settings` bootstrap table shared as
--   foundation primitives across Strategies, Ledger, Market Events, Planning,
--   Playbooks, Research, and Settlements.
--
-- Integrity & Concurrency Invariants:
--   1. `currency_code` enforces the exact four 3-letter ISO-4217 currency codes
--      supported by `enver::shared::money::Currency` (`USD`, `EUR`, `GBP`, `CAD`),
--      paired everywhere with `BIGINT` minor units (never `FLOAT8` or `MONEY`).
--   2. `domain_category_slug` enforces the exact six canonical domain slugs
--      supported by `enver::shared::category::DomainCategory`.
--   3. `set_row_updated_at()` pins `search_path = pg_catalog, public` to prevent
--      object-shadowing attacks and advances `updated_at` monotonically via
--      `clock_timestamp()` on `BEFORE UPDATE`.
--   4. `workspace_settings` enforces a strict single-row invariant via
--      `singleton_key BOOLEAN PRIMARY KEY DEFAULT TRUE CHECK (singleton_key)`
--      and uses PostgreSQL 19 built-in `uuidv7()` while forbidding the nil UUID.
-- =============================================================================

SET LOCAL lock_timeout = '5s';

CREATE DOMAIN currency_code AS TEXT
    CONSTRAINT currency_code_iso4217_check
    CHECK (VALUE IN ('USD', 'EUR', 'GBP', 'CAD'));

CREATE DOMAIN domain_category_slug AS TEXT
    CONSTRAINT domain_category_slug_valid_check
    CHECK (VALUE IN ('sports', 'elections', 'macroecon', 'assets', 'weather', 'counts'));

CREATE OR REPLACE FUNCTION set_row_updated_at()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    NEW.updated_at := clock_timestamp();
    RETURN NEW;
END;
$$;

CREATE TABLE workspace_settings (
    singleton_key BOOLEAN PRIMARY KEY DEFAULT TRUE
        CONSTRAINT workspace_settings_singleton_check CHECK (singleton_key),
    id UUID NOT NULL DEFAULT uuidv7()
        CONSTRAINT workspace_settings_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    workspace_name TEXT NOT NULL
        CONSTRAINT workspace_settings_name_check
        CHECK (btrim(workspace_name) <> '' AND char_length(workspace_name) <= 120),
    default_currency currency_code NOT NULL DEFAULT 'USD',
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TRIGGER workspace_settings_set_updated_at
    BEFORE UPDATE ON workspace_settings
    FOR EACH ROW
    EXECUTE FUNCTION set_row_updated_at();

INSERT INTO workspace_settings (workspace_name, default_currency)
VALUES ('Enver', 'USD')
ON CONFLICT (singleton_key) DO NOTHING;
