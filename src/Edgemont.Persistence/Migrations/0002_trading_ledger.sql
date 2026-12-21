-- =============================================================================
-- Migration: 0002_trading_ledger.sql
-- Bounded Context: Double-Entry Trading Ledger (`src/ledger/`)
-- Purpose:
--   Establishes the GnuCash-inspired double-entry accounting persistence schema
--   for Enver Strategies: isolated per-Strategy `ledger_books`, hierarchical
--   `ledger_accounts` (8 locked system root accounts plus arbitrary user
--   sub-accounts), immutable `ledger_transactions`, signed `BIGINT` minor-unit
--   `ledger_splits`, and contract cost-basis `ledger_lots`.
--
-- Integrity & Concurrency Invariants:
--   1. Exact minor-unit money (`BIGINT` + `currency_code`): zero floating-point
--      columns exist anywhere in the ledger schema. Every split enforces
--      `amount_minor <> 0`.
--   2. Cross-entity tenant & currency isolation: composite unique keys
--      `(strategy_id, id, currency)` paired with composite `FOREIGN KEY`
--      constraints make cross-Strategy account/lot links and mixed-currency
--      splits structurally unrepresentable at the database level.
--   3. Deferred zero-sum double-entry invariant: `DEFERRABLE INITIALLY DEFERRED`
--      constraint triggers on both `ledger_transactions` and `ledger_splits`
--      assert at `COMMIT` that every transaction has `COUNT(*) >= 2` splits,
--      `SUM(amount_minor) = 0`, and uniform `pending`/`voided` split status so
--      both total splits and confirmed (`cleared`/`reconciled`) splits always
--      balance to exact zero.
--   4. Append-only journal immutability: `BEFORE UPDATE OR DELETE` triggers
--      forbid deleting transactions/splits or mutating posted amounts/accounts;
--      only forward split-status progressions (`pending -> cleared|voided`,
--      `cleared -> reconciled`) are permitted, while corrections to posted
--      entries require an explicit `reversal` transaction.
--   5. Exact proportional lot cost basis: `ledger_lots` enforces
--      `0 <= contracts_remaining <= contracts_opened`,
--      `(contracts_remaining = 0) = (remaining_cost_basis_minor = 0)`,
--      `contracts_remaining = 0 OR remaining_cost_basis_minor >= contracts_remaining`,
--      and `UNIQUE (id, settlement_key)` for idempotent deadline settlements.
-- =============================================================================

SET LOCAL lock_timeout = '5s';

-- -----------------------------------------------------------------------------
-- 1. Per-Strategy Ledger Books
-- -----------------------------------------------------------------------------
CREATE TABLE ledger_books (
    strategy_id UUID PRIMARY KEY
        CONSTRAINT ledger_books_non_nil_strategy_check
        CHECK (strategy_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    currency currency_code NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ledger_books_strategy_currency_key UNIQUE (strategy_id, currency)
);

CREATE TRIGGER ledger_books_set_updated_at
    BEFORE UPDATE ON ledger_books
    FOR EACH ROW
    EXECUTE FUNCTION set_row_updated_at();

-- -----------------------------------------------------------------------------
-- 2. Hierarchical Chart of Accounts (`Account.h`)
-- -----------------------------------------------------------------------------
CREATE TABLE ledger_accounts (
    id UUID PRIMARY KEY DEFAULT uuidv7()
        CONSTRAINT ledger_accounts_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    strategy_id UUID NOT NULL,
    parent_id UUID NULL,
    currency currency_code NOT NULL,
    account_kind TEXT NOT NULL
        CONSTRAINT ledger_accounts_kind_check
        CHECK (account_kind IN ('asset', 'equity', 'income', 'expense')),
    system_role TEXT NULL
        CONSTRAINT ledger_accounts_system_role_check
        CHECK (
            system_role IS NULL
            OR system_role IN (
                'available_cash',
                'protected_reserve',
                'open_positions',
                'deposits',
                'withdrawals',
                'trading_gains',
                'trading_losses',
                'trading_and_venue_fees'
            )
        ),
    code TEXT NOT NULL
        CONSTRAINT ledger_accounts_code_check
        CHECK (btrim(code) <> '' AND char_length(code) <= 32),
    name TEXT NOT NULL
        CONSTRAINT ledger_accounts_name_check
        CHECK (btrim(name) <> '' AND char_length(name) <= 80),
    description TEXT NOT NULL DEFAULT ''
        CONSTRAINT ledger_accounts_description_check
        CHECK (char_length(description) <= 280),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ledger_accounts_no_self_parent_check
        CHECK (parent_id IS NULL OR parent_id <> id),
    CONSTRAINT ledger_accounts_root_vs_child_check
        CHECK (
            (system_role IS NOT NULL AND parent_id IS NULL)
            OR (system_role IS NULL AND parent_id IS NOT NULL)
        ),
    CONSTRAINT ledger_accounts_role_kind_alignment_check
        CHECK (
            system_role IS NULL
            OR (
                system_role IN ('available_cash', 'protected_reserve', 'open_positions')
                AND account_kind = 'asset'
            )
            OR (
                system_role IN ('deposits', 'withdrawals')
                AND account_kind = 'equity'
            )
            OR (
                system_role = 'trading_gains'
                AND account_kind = 'income'
            )
            OR (
                system_role IN ('trading_losses', 'trading_and_venue_fees')
                AND account_kind = 'expense'
            )
        ),
    CONSTRAINT ledger_accounts_strategy_id_currency_key
        UNIQUE (strategy_id, id, currency),
    CONSTRAINT ledger_accounts_unique_system_role_key
        UNIQUE (strategy_id, system_role),
    CONSTRAINT ledger_accounts_unique_code_key
        UNIQUE (strategy_id, code),
    CONSTRAINT ledger_accounts_unique_sibling_name_key
        UNIQUE NULLS NOT DISTINCT (strategy_id, parent_id, name),
    CONSTRAINT ledger_accounts_book_fk
        FOREIGN KEY (strategy_id, currency)
        REFERENCES ledger_books (strategy_id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_accounts_parent_fk
        FOREIGN KEY (strategy_id, parent_id, currency)
        REFERENCES ledger_accounts (strategy_id, id, currency)
        ON DELETE RESTRICT
);

CREATE INDEX ledger_accounts_strategy_parent_idx
    ON ledger_accounts (strategy_id, parent_id);

CREATE TRIGGER ledger_accounts_set_updated_at
    BEFORE UPDATE ON ledger_accounts
    FOR EACH ROW
    EXECUTE FUNCTION set_row_updated_at();

CREATE OR REPLACE FUNCTION enforce_ledger_account_invariants()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        IF OLD.system_role IS NOT NULL THEN
            RAISE EXCEPTION 'locked system ledger accounts cannot be deleted'
                USING ERRCODE = '23514';
        END IF;
        RETURN OLD;
    END IF;

    IF OLD.strategy_id <> NEW.strategy_id
        OR OLD.currency <> NEW.currency
        OR OLD.account_kind <> NEW.account_kind
        OR OLD.system_role IS DISTINCT FROM NEW.system_role
    THEN
        RAISE EXCEPTION 'ledger account identity, currency, kind, and system role are immutable'
            USING ERRCODE = '23514';
    END IF;

    IF OLD.system_role IS NOT NULL AND (OLD.name <> NEW.name OR OLD.code <> NEW.code) THEN
        RAISE EXCEPTION 'locked system ledger account names and codes cannot be altered'
            USING ERRCODE = '23514';
    END IF;

    RETURN NEW;
END;
$$;

CREATE TRIGGER ledger_accounts_protect_system_accounts
    BEFORE UPDATE OR DELETE ON ledger_accounts
    FOR EACH ROW
    EXECUTE FUNCTION enforce_ledger_account_invariants();

-- -----------------------------------------------------------------------------
-- 3. Immutable Double-Entry Journal Transactions (`Transaction.h`)
-- -----------------------------------------------------------------------------
CREATE TABLE ledger_transactions (
    id UUID PRIMARY KEY DEFAULT uuidv7()
        CONSTRAINT ledger_transactions_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    strategy_id UUID NOT NULL,
    currency currency_code NOT NULL,
    entry_kind TEXT NOT NULL
        CONSTRAINT ledger_transactions_kind_check
        CHECK (
            entry_kind IN (
                'opening_funding',
                'deposit',
                'withdrawal',
                'reserve_transfer',
                'cash_reallocation',
                'trade_open',
                'trade_sale',
                'settlement',
                'reversal'
            )
        ),
    description TEXT NOT NULL
        CONSTRAINT ledger_transactions_description_check
        CHECK (btrim(description) <> '' AND char_length(description) <= 240),
    external_ref TEXT NULL
        CONSTRAINT ledger_transactions_external_ref_check
        CHECK (
            external_ref IS NULL
            OR (btrim(external_ref) <> '' AND char_length(external_ref) <= 120)
        ),
    reverses_transaction_id UUID NULL,
    posted_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ledger_transactions_reversal_link_check
        CHECK ((entry_kind = 'reversal') = (reverses_transaction_id IS NOT NULL)),
    CONSTRAINT ledger_transactions_no_self_reversal_check
        CHECK (reverses_transaction_id IS NULL OR reverses_transaction_id <> id),
    CONSTRAINT ledger_transactions_strategy_id_currency_key
        UNIQUE (strategy_id, id, currency),
    CONSTRAINT ledger_transactions_single_reversal_key
        UNIQUE (strategy_id, reverses_transaction_id),
    CONSTRAINT ledger_transactions_book_fk
        FOREIGN KEY (strategy_id, currency)
        REFERENCES ledger_books (strategy_id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_transactions_reverses_fk
        FOREIGN KEY (strategy_id, reverses_transaction_id, currency)
        REFERENCES ledger_transactions (strategy_id, id, currency)
        ON DELETE RESTRICT
);

CREATE INDEX ledger_transactions_strategy_posted_idx
    ON ledger_transactions (strategy_id, posted_at DESC, id DESC);

-- -----------------------------------------------------------------------------
-- 4. Contract Cost-Basis Position Lots (`gnc-lot.h`)
-- -----------------------------------------------------------------------------
CREATE TABLE ledger_lots (
    id UUID PRIMARY KEY DEFAULT uuidv7()
        CONSTRAINT ledger_lots_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    strategy_id UUID NOT NULL,
    open_positions_account_id UUID NOT NULL,
    currency currency_code NOT NULL,
    market_event_id UUID NOT NULL
        CONSTRAINT ledger_lots_non_nil_event_check
        CHECK (market_event_id <> '00000000-0000-0000-0000-000000000000'::uuid),
    option_ticker TEXT NOT NULL
        CONSTRAINT ledger_lots_option_ticker_check
        CHECK (btrim(option_ticker) <> '' AND char_length(option_ticker) <= 96),
    side TEXT NOT NULL
        CONSTRAINT ledger_lots_side_check
        CHECK (side IN ('yes', 'no')),
    contracts_opened BIGINT NOT NULL
        CONSTRAINT ledger_lots_contracts_opened_check
        CHECK (contracts_opened > 0),
    contracts_remaining BIGINT NOT NULL
        CONSTRAINT ledger_lots_contracts_remaining_check
        CHECK (contracts_remaining >= 0 AND contracts_remaining <= contracts_opened),
    unit_cost_minor BIGINT NOT NULL
        CONSTRAINT ledger_lots_unit_cost_check
        CHECK (unit_cost_minor > 0),
    opening_cost_basis_minor BIGINT NOT NULL
        CONSTRAINT ledger_lots_opening_basis_check
        CHECK (opening_cost_basis_minor = contracts_opened * unit_cost_minor),
    remaining_cost_basis_minor BIGINT NOT NULL
        CONSTRAINT ledger_lots_remaining_basis_check
        CHECK (
            remaining_cost_basis_minor >= 0
            AND remaining_cost_basis_minor <= opening_cost_basis_minor
        ),
    lot_status TEXT NOT NULL
        CONSTRAINT ledger_lots_status_check
        CHECK (lot_status IN ('open', 'settlement_staged', 'closed')),
    opened_tx_id UUID NOT NULL,
    staged_settlement_tx_id UUID NULL,
    settlement_key TEXT NULL
        CONSTRAINT ledger_lots_settlement_key_check
        CHECK (
            settlement_key IS NULL
            OR (btrim(settlement_key) <> '' AND char_length(settlement_key) <= 120)
        ),
    closed_tx_id UUID NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ledger_lots_zero_coupling_check
        CHECK ((contracts_remaining = 0) = (remaining_cost_basis_minor = 0)),
    CONSTRAINT ledger_lots_basis_floor_check
        CHECK (contracts_remaining = 0 OR remaining_cost_basis_minor >= contracts_remaining),
    CONSTRAINT ledger_lots_status_lifecycle_check
        CHECK (
            (
                lot_status = 'open'
                AND contracts_remaining > 0
                AND staged_settlement_tx_id IS NULL
                AND closed_tx_id IS NULL
            )
            OR (
                lot_status = 'settlement_staged'
                AND contracts_remaining > 0
                AND staged_settlement_tx_id IS NOT NULL
                AND settlement_key IS NOT NULL
                AND closed_tx_id IS NULL
            )
            OR (
                lot_status = 'closed'
                AND contracts_remaining = 0
                AND staged_settlement_tx_id IS NULL
                AND closed_tx_id IS NOT NULL
            )
        ),
    CONSTRAINT ledger_lots_strategy_id_currency_key
        UNIQUE (strategy_id, id, currency),
    CONSTRAINT ledger_lots_idempotent_settlement_key
        UNIQUE (id, settlement_key),
    CONSTRAINT ledger_lots_account_fk
        FOREIGN KEY (strategy_id, open_positions_account_id, currency)
        REFERENCES ledger_accounts (strategy_id, id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_lots_opened_tx_fk
        FOREIGN KEY (strategy_id, opened_tx_id, currency)
        REFERENCES ledger_transactions (strategy_id, id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_lots_staged_tx_fk
        FOREIGN KEY (strategy_id, staged_settlement_tx_id, currency)
        REFERENCES ledger_transactions (strategy_id, id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_lots_closed_tx_fk
        FOREIGN KEY (strategy_id, closed_tx_id, currency)
        REFERENCES ledger_transactions (strategy_id, id, currency)
        ON DELETE RESTRICT
);

CREATE INDEX ledger_lots_strategy_status_idx
    ON ledger_lots (strategy_id, lot_status, created_at DESC);

CREATE INDEX ledger_lots_event_status_idx
    ON ledger_lots (market_event_id, lot_status);

CREATE TRIGGER ledger_lots_set_updated_at
    BEFORE UPDATE ON ledger_lots
    FOR EACH ROW
    EXECUTE FUNCTION set_row_updated_at();

-- -----------------------------------------------------------------------------
-- 5. Signed Minor-Unit Journal Splits (`Split.h`)
-- -----------------------------------------------------------------------------
CREATE TABLE ledger_splits (
    id UUID PRIMARY KEY DEFAULT uuidv7()
        CONSTRAINT ledger_splits_non_nil_id_check
        CHECK (id <> '00000000-0000-0000-0000-000000000000'::uuid),
    transaction_id UUID NOT NULL,
    strategy_id UUID NOT NULL,
    account_id UUID NOT NULL,
    lot_id UUID NULL,
    currency currency_code NOT NULL,
    line_ordinal INTEGER NOT NULL
        CONSTRAINT ledger_splits_ordinal_check
        CHECK (line_ordinal >= 0),
    amount_minor BIGINT NOT NULL
        CONSTRAINT ledger_splits_nonzero_amount_check
        CHECK (amount_minor <> 0),
    status TEXT NOT NULL
        CONSTRAINT ledger_splits_status_check
        CHECK (status IN ('pending', 'cleared', 'reconciled', 'voided')),
    memo TEXT NOT NULL DEFAULT ''
        CONSTRAINT ledger_splits_memo_check
        CHECK (char_length(memo) <= 240),
    reconciled_at TIMESTAMPTZ NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ledger_splits_reconciled_ts_check
        CHECK ((status = 'reconciled') = (reconciled_at IS NOT NULL)),
    CONSTRAINT ledger_splits_tx_ordinal_key
        UNIQUE (transaction_id, line_ordinal),
    CONSTRAINT ledger_splits_tx_fk
        FOREIGN KEY (strategy_id, transaction_id, currency)
        REFERENCES ledger_transactions (strategy_id, id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_splits_account_fk
        FOREIGN KEY (strategy_id, account_id, currency)
        REFERENCES ledger_accounts (strategy_id, id, currency)
        ON DELETE RESTRICT,
    CONSTRAINT ledger_splits_lot_fk
        FOREIGN KEY (strategy_id, lot_id, currency)
        REFERENCES ledger_lots (strategy_id, id, currency)
        ON DELETE RESTRICT
);

CREATE INDEX ledger_splits_tx_idx
    ON ledger_splits (transaction_id, line_ordinal);

CREATE INDEX ledger_splits_strategy_account_status_idx
    ON ledger_splits (strategy_id, account_id, status)
    INCLUDE (amount_minor, transaction_id);

CREATE INDEX ledger_splits_lot_idx
    ON ledger_splits (lot_id)
    WHERE lot_id IS NOT NULL;

-- -----------------------------------------------------------------------------
-- 6. Immutability & Deferred Zero-Sum Double-Entry Triggers
-- -----------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION forbid_ledger_transaction_mutation()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    RAISE EXCEPTION 'posted ledger transactions are immutable; post a reversing transaction instead'
        USING ERRCODE = '23514';
END;
$$;

CREATE TRIGGER ledger_transactions_immutability_guard
    BEFORE UPDATE OR DELETE ON ledger_transactions
    FOR EACH ROW
    EXECUTE FUNCTION forbid_ledger_transaction_mutation();

CREATE OR REPLACE FUNCTION enforce_ledger_split_immutability()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION 'ledger splits cannot be deleted; post a reversing transaction instead'
            USING ERRCODE = '23514';
    END IF;

    IF OLD.id <> NEW.id
        OR OLD.transaction_id <> NEW.transaction_id
        OR OLD.strategy_id <> NEW.strategy_id
        OR OLD.account_id <> NEW.account_id
        OR OLD.lot_id IS DISTINCT FROM NEW.lot_id
        OR OLD.currency <> NEW.currency
        OR OLD.line_ordinal <> NEW.line_ordinal
        OR OLD.amount_minor <> NEW.amount_minor
        OR OLD.memo <> NEW.memo
        OR OLD.created_at <> NEW.created_at
    THEN
        RAISE EXCEPTION 'ledger split amounts, accounts, and metadata are immutable once recorded'
            USING ERRCODE = '23514';
    END IF;

    IF OLD.status = NEW.status THEN
        RETURN NEW;
    END IF;

    IF (OLD.status = 'pending' AND NEW.status IN ('cleared', 'voided'))
        OR (OLD.status = 'cleared' AND NEW.status = 'reconciled')
    THEN
        RETURN NEW;
    END IF;

    RAISE EXCEPTION 'invalid ledger split status transition from % to %', OLD.status, NEW.status
        USING ERRCODE = '23514';
END;
$$;

CREATE TRIGGER ledger_splits_immutability_guard
    BEFORE UPDATE OR DELETE ON ledger_splits
    FOR EACH ROW
    EXECUTE FUNCTION enforce_ledger_split_immutability();

CREATE OR REPLACE FUNCTION assert_ledger_transaction_zero_sum(p_transaction_id UUID)
RETURNS VOID
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
DECLARE
    v_tx_exists BOOLEAN;
    v_split_count BIGINT;
    v_amount_sum NUMERIC;
    v_pending_count BIGINT;
    v_voided_count BIGINT;
BEGIN
    SELECT EXISTS (
        SELECT 1
          FROM public.ledger_transactions
         WHERE id = p_transaction_id
    )
    INTO v_tx_exists;

    SELECT COUNT(*),
           COALESCE(SUM(amount_minor), 0),
           COUNT(*) FILTER (WHERE status = 'pending'),
           COUNT(*) FILTER (WHERE status = 'voided')
      INTO v_split_count, v_amount_sum, v_pending_count, v_voided_count
      FROM public.ledger_splits
     WHERE transaction_id = p_transaction_id;

    IF NOT v_tx_exists AND v_split_count = 0 THEN
        RETURN;
    END IF;

    IF v_split_count < 2 THEN
        RAISE EXCEPTION 'double-entry transaction % requires at least 2 splits (found %)',
            p_transaction_id, v_split_count
            USING ERRCODE = '23514';
    END IF;

    IF v_amount_sum <> 0 THEN
        RAISE EXCEPTION 'double-entry transaction % splits do not sum to zero (net minor units: %)',
            p_transaction_id, v_amount_sum
            USING ERRCODE = '23514';
    END IF;

    IF v_pending_count > 0 AND v_pending_count <> v_split_count THEN
        RAISE EXCEPTION 'double-entry transaction % cannot mix pending and confirmed splits',
            p_transaction_id
            USING ERRCODE = '23514';
    END IF;

    IF v_voided_count > 0 AND v_voided_count <> v_split_count THEN
        RAISE EXCEPTION 'double-entry transaction % cannot mix voided and active splits',
            p_transaction_id
            USING ERRCODE = '23514';
    END IF;
END;
$$;

CREATE OR REPLACE FUNCTION verify_ledger_transaction_commit_trg()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    PERFORM public.assert_ledger_transaction_zero_sum(NEW.id);
    RETURN NULL;
END;
$$;

CREATE OR REPLACE FUNCTION verify_ledger_splits_commit_trg()
RETURNS TRIGGER
LANGUAGE plpgsql
SET search_path = pg_catalog, public
AS $$
BEGIN
    IF TG_OP IN ('INSERT', 'UPDATE') THEN
        PERFORM public.assert_ledger_transaction_zero_sum(NEW.transaction_id);
    END IF;

    IF TG_OP = 'DELETE'
        OR (TG_OP = 'UPDATE' AND OLD.transaction_id <> NEW.transaction_id)
    THEN
        PERFORM public.assert_ledger_transaction_zero_sum(OLD.transaction_id);
    END IF;

    RETURN NULL;
END;
$$;

CREATE CONSTRAINT TRIGGER ledger_transactions_zero_sum_deferred_check
    AFTER INSERT OR UPDATE ON ledger_transactions
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW
    EXECUTE FUNCTION verify_ledger_transaction_commit_trg();

CREATE CONSTRAINT TRIGGER ledger_splits_zero_sum_deferred_check
    AFTER INSERT OR UPDATE OR DELETE ON ledger_splits
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW
    EXECUTE FUNCTION verify_ledger_splits_commit_trg();
