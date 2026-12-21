# Client Authentication, `pg_hba.conf`, TLS/mTLS & OAuth 2.0

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 20 Client Authentication*, *Ch. 50 OAuth Validator Modules*, *Appendix E.1 Release 19*, and *Appendix F.2 `auth_delay` / F.44 `sslinfo`*).

## 1. `pg_hba.conf` Best Practices

Rules in `pg_hba.conf` are evaluated **top-to-bottom; first match wins** (if the matching rule fails authentication, PostgreSQL rejects the connection and does **not** fall through to later rules!).

```text
# TYPE  DATABASE        USER            ADDRESS                 METHOD [OPTIONS]
local   all             postgres                                peer
hostnossl all           all             0.0.0.0/0               reject
hostnossl all           all             ::/0                    reject
hostssl appdb           app_rw          10.0.0.0/8              scram-sha-256
hostssl appdb           svc_cert        10.0.0.0/8              cert map=svc_map
```

- **Reload without restart:** `SELECT pg_reload_conf();` and verify parsed rules with `SELECT * FROM pg_hba_file_rules;` (check the `error` column!).
- **`peer` for local Unix sockets:** Maps OS kernel UID to PostgreSQL role—secure for local maintenance without passwords.
- **`reject` explicit `hostnossl`:** Guarantees cleartext TCP connections are never accepted even if a later rule matches.

## 2. Password Hardening & PG 19 Changes

```ini
# postgresql.conf
password_encryption = 'scram-sha-256'
md5_password_warnings = on                    # PG 19 default: warns on MD5 login
password_expiration_warning_threshold = '7d'  # PG 19 default: warns 7d before VALID UNTIL
```

- **PG 19 MD5 deprecation:** Successful MD5 logins now emit a warning; rotate passwords while `password_encryption = 'scram-sha-256'` so `pg_authid.rolpassword` stores `SCRAM-SHA-256$...`.
- **PG 19 RADIUS removal:** `radius` HBA method was removed because PostgreSQL only supported UDP RADIUS. Migrate to `ldap` (over LDAPS/StartTLS), `gss`, `cert`, or `oauth`.
- **Brute-force dampening (`auth_delay`):** Add `auth_delay` to `shared_preload_libraries` (`auth_delay.milliseconds = 500`) to insert a delay after failed auth attempts.

## 3. TLS & Mutual TLS (mTLS) (`cert`)

```ini
# postgresql.conf
ssl = on
ssl_min_protocol_version = 'TLSv1.3'   # or 'TLSv1.2' if legacy clients exist
ssl_cert_file = 'server.crt'
ssl_key_file  = 'server.key'
ssl_ca_file   = 'root.crt'             # required for clientcert=verify-ca / verify-full / cert
```

- **`cert` authentication:** Requires `hostssl`, validates the client certificate against `ssl_ca_file`, and matches the certificate's `CN` (or `DN` with `clientname=DN`) against the PostgreSQL username (optionally translated via `pg_ident.conf` `map=...`).
- **Two-factor `scram-sha-256` + mTLS:** Add `clientcert=verify-full` option to a `hostssl ... scram-sha-256` line so clients must present both a valid client cert and a SCRAM password.
- **Inspect active TLS state:** Query `pg_stat_ssl` (`ssl`, `version`, `cipher`, `client_dn`, `client_serial`) or use `sslinfo` extension functions inside a session.

## 4. OAuth 2.0 Authentication & Validator Modules (Ch. 20.14, Ch. 50)

PostgreSQL supports RFC 6750 OAuth 2.0 bearer-token authentication for IdP/OIDC integration:

```text
# pg_hba.conf (ALWAYS use hostssl — bearer tokens are cleartext without TLS!)
hostssl appdb  +oauth_users  10.0.0.0/8  oauth issuer="https://idp.example.com" scope="pg:connect" validator="my_oauth_validator" map="oidc_sub_map"
```

- **`issuer` exact-match rule:** `libpq` requires the server's `issuer` to match the discovery document's `issuer` identifier **and** the client's `oauth_issuer` byte-for-byte (no trailing-slash or case differences).
- **Validator modules (`oauth_validator_libraries`, Ch. 50):** PostgreSQL delegates token verification to a loaded C validator module, which must:
  1. **Validate the token** (online via RFC 7662 Token Introspection within `authentication_timeout`, or offline via cryptographic JWT signature + `iss`/`aud`/`exp`/`nbf` verification).
  2. **Check required `scope`s** matching the `pg_hba.conf` entry.
  3. **Return the authenticated identity (`authn_id`)** for mapping via `pg_ident.conf` (unless `delegate_ident_mapping=1` delegates authorization to the validator itself).
