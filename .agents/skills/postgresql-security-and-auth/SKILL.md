---
name: postgresql-security-and-auth
description: >-
  Guides PostgreSQL 19 authentication, TLS/mTLS, OAuth 2.0, roles, privileges,
  function hardening, and Row-Level Security (RLS): pg_hba.conf hostssl +
  scram-sha-256, PG 19 MD5 deprecation warnings, password_expiration_warning_threshold,
  RADIUS removal, OAuth 2.0 bearer auth & validator modules (Ch. 50), least-privilege
  roles, predefined pg_* roles, PG 19 GRANT/REVOKE GRANTED BY, SECURITY DEFINER
  search_path hardening, and RLS PERMISSIVE/RESTRICTIVE policies with
  security_invoker views. Use when configuring auth, roles, privileges, or RLS.
---

# PostgreSQL 19 Security, Authentication, Roles & RLS

Authoritative authentication, authorization, and database-hardening guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 5.9–5.10 Privileges & Row Security*, *Ch. 20 Client Authentication*, *Ch. 21 Database Roles*, *Ch. 50 OAuth Validator Modules*, *Appendix E.1 Release 19*, and *Appendix F `auth_delay`/`sslinfo`*).

> **Scope Distinction:** Use **`postgresql-security-and-auth`** for `pg_hba.conf`, TLS/mTLS, OAuth 2.0, roles, `GRANT`/`REVOKE`, `SECURITY DEFINER`, and Row-Level Security (RLS). Use **`postgresql-schema-and-ddl`** for `public` schema/DDL ownership and `search_path` structure; **`postgresql-plpgsql-triggers-and-functions`** for function/trigger authoring; **`postgresql-server-configuration-and-maintenance`** for server startup/network config; and **`postgresql-libpq-and-wire-protocol`** for client-side `sslmode`/`oauth_*` connection parameters.

## High-Priority Security & Auth Rules

### 1. Transport, Password & OAuth 2.0 Authentication (Ch. 20, Ch. 50)
- **Enforce TLS and `scram-sha-256` in `pg_hba.conf`:** Use `hostssl` (and `hostnossl ... reject`) for all network connections, `ssl_min_protocol_version = 'TLSv1.3'` (or `'TLSv1.2'`), and `password_encryption = 'scram-sha-256'`. Never use `trust` on network interfaces.
- **PG 19 auth changes to act on:**
  - `md5` password authentication now emits a deprecation warning on login (controlled by `md5_password_warnings`); migrate all `md5` hashes in `pg_authid` to `scram-sha-256`.
  - `password_expiration_warning_threshold` (default `7d`) warns clients before `VALID UNTIL` password expiration.
  - `radius` authentication has been **removed** (UDP-only RADIUS was unfixably insecure).
  - Carriage returns (`\r`) and line feeds (`\n`) are forbidden in role, database, and tablespace names.
- **Use OAuth 2.0 (`oauth`) strictly over `hostssl`:** Configure `issuer`, `scope`, and a trusted `oauth_validator_libraries` module (Ch. 50); bearer tokens are sent in cleartext without TLS, and `issuer` must match the OIDC discovery document verbatim.

### 2. Least-Privilege Roles & Privileges (Ch. 5.9, Ch. 21)
- **Separate schema-owner roles from runtime application roles:** Never run application traffic as a `SUPERUSER` or as the table owner! Grant the app role only `USAGE` on schemas and `SELECT`/`INSERT`/`UPDATE`/`DELETE` on tables (plus `ALTER DEFAULT PRIVILEGES FOR ROLE migrator ...`).
- **Use predefined roles instead of `SUPERUSER`:** Prefer `pg_read_all_data`, `pg_write_all_data`, `pg_monitor`, `pg_stat_scan_tables`, `pg_checkpoint`, and `pg_signal_backend` for ops/observability accounts.
- **PG 19 `GRANT`/`REVOKE ... GRANTED BY`:** Explicitly specify the effective grantor role when adjusting privileges on behalf of a group/admin role.
- **Always pin `search_path` on `SECURITY DEFINER` functions:** An unpinned `SECURITY DEFINER` function is a classic privilege-escalation vector. Always write `SET search_path = pg_catalog, pg_temp` (or `pg_catalog, app`) and `REVOKE ALL ON FUNCTION ... FROM PUBLIC`.

### 3. Row-Level Security (RLS) & Views (Ch. 5.10)
- **Table owners and `SUPERUSER`/`BYPASSRLS` bypass RLS by default:** Either ensure app roles are non-owners, or add `ALTER TABLE ... FORCE ROW LEVEL SECURITY` (still bypassed by `SUPERUSER`/`BYPASSRLS`).
- **Always set `WITH (security_invoker = true)` on views over RLS tables:** Default views execute as the view owner and silently bypass the caller's RLS policies!
- **Index RLS filter columns and distinguish `USING` vs. `WITH CHECK`:** `USING` filters existing rows (`SELECT`/`UPDATE`/`DELETE`), while `WITH CHECK` validates new/modified rows (`INSERT`/`UPDATE`). Combine `PERMISSIVE` (OR'd) and `RESTRICTIVE` (AND'd) policies deliberately.

## Quick Security Audit SQL

```sql
-- 1. Find roles still using deprecated MD5 hashes or holding SUPERUSER/BYPASSRLS
SELECT rolname, rolsuper, rolbypassrls, rolvaliduntil,
       CASE WHEN rolpassword LIKE 'md5%' THEN 'MD5 (MIGRATE!)'
            WHEN rolpassword LIKE 'SCRAM-SHA-256%' THEN 'SCRAM-SHA-256'
            ELSE 'none/other' END AS pw_type
FROM pg_authid
WHERE rolcanlogin;

-- 2. Find SECURITY DEFINER functions missing an explicit search_path
SELECT n.nspname, p.proname, p.proconfig
FROM pg_proc p
JOIN pg_namespace n ON n.oid = p.pronamespace
WHERE p.prosecdef
  AND (p.proconfig IS NULL OR NOT EXISTS (
      SELECT 1 FROM unnest(p.proconfig) cfg WHERE cfg LIKE 'search_path=%'
  ));
```

## References
- [Client Authentication, `pg_hba.conf`, TLS/mTLS & OAuth 2.0](./references/client-auth-tls-and-oauth.md) — `pg_hba.conf` ordering, `scram-sha-256`, PG 19 MD5/expiration/RADIUS changes, mTLS `cert` + `pg_ident.conf`, OAuth 2.0 validator modules, and `auth_delay`/`sslinfo`.
- [Database Roles, Privileges, Predefined Roles & `SECURITY DEFINER`](./references/roles-privileges-and-function-security.md) — Owner vs. app role separation, `CREATEROLE`/`ADMIN`/`SET`, PG 19 `GRANTED BY`, `ALTER DEFAULT PRIVILEGES`, predefined `pg_*` roles, and function hardening.
- [Row-Level Security (RLS) & Security-Invoker Views](./references/row-level-security-and-views.md) — `USING` vs `WITH CHECK`, `PERMISSIVE` vs `RESTRICTIVE`, `FORCE ROW LEVEL SECURITY`, `security_invoker`/`security_barrier` views, and RLS performance indexing.
