---
name: postgresql-libpq-and-wire-protocol
description: >-
  Guides PostgreSQL 19 libpq C client programming, connection strings, and
  Frontend/Backend Wire Protocol v3: sslmode=verify-full + sslnegotiation=direct
  + channel_binding=require, multi-host target_session_attrs & load_balance_hosts,
  OAuth 2.0 client params & PG 19 oauth_ca_file / PQAUTHDATA_OAUTH_BEARER_TOKEN_V2,
  PQexecParams/PQexecPrepared, non-blocking async I/O, PQsetChunkedRowsMode,
  Pipeline Mode (PQenterPipelineMode/PQpipelineSync), COPY streaming, and Wire
  Protocol v3 Extended Query framing (Parse/Bind/Describe/Execute/Sync). Use
  when writing C/C++ libpq clients, drivers, poolers, or debugging connections.
---

# PostgreSQL 19 `libpq` & Frontend/Backend Wire Protocol

Authoritative client-library and wire-protocol guide distilled from **PostgreSQL 19.0 Documentation** (*Ch. 32 `libpq` — C Library*, *Ch. 54 Frontend/Backend Protocol*, and *Appendix E.1.3.6 Release 19*).

> **Scope Distinction:** Use **`postgresql-libpq-and-wire-protocol`** for `libpq` C APIs, connection URIs, TLS/OAuth client configuration, pipeline mode, chunked row streaming, and Wire Protocol v3 message framing. Use **`postgresql-security-and-auth`** for server-side `pg_hba.conf`, TLS certs, and OAuth validator modules; **`postgresql-queries-and-dml`** for SQL/COPY syntax; and **`postgresql-monitoring-and-troubleshooting`** for `SQLSTATE` error classification.

## High-Priority `libpq` & Wire Protocol Rules

### 1. Hardened Connection Strings, Failover & PG 19 OAuth Client Options (Ch. 32.1)
- **Always use `sslmode=verify-full` (with `sslrootcert=system` or pinned CA) + `channel_binding=require` in production:** `sslmode=require` encrypts traffic without verifying server identity (vulnerable to MITM!). Use `sslnegotiation=direct` with TLSv1.3 (ALPN `postgresql`) to eliminate one handshake round-trip.
- **Always set `connect_timeout` and TCP keepalives (`keepalives_idle`, `keepalives_interval`, `keepalives_count`)** so dead sockets fail fast instead of hanging indefinitely.
- **Route reads/writes natively across multi-host URIs:** Pass comma-separated `host=h1,h2` with `target_session_attrs=read-write` (for primaries) or `prefer-standby` + `load_balance_hosts=random` (for read replicas).
- **PG 19 OAuth client updates:** Set `oauth_ca_file` (or `PGOAUTHCAFILE`) when using a private CA for OAuth discovery/token endpoints; use `PGOAUTHDEBUG` for granular OAuth diagnostics; custom C OAuth flows should implement `PQAUTHDATA_OAUTH_BEARER_TOKEN_V2` (precomputed issuer ID + structured error reporting).

### 2. Parameterized Queries, Chunked Streaming & Pipeline Mode (Ch. 32.3–32.5)
- **Never interpolate untrusted data into `PQexec`:** Always use `PQexecParams` / `PQexecPrepared` (Extended Query protocol) so values travel out-of-band from SQL syntax. Keep parameter counts well below the 65,535 wire-protocol limit (pass typed arrays `= ANY($1)` instead).
- **Stream large result sets with `PQsetChunkedRowsMode(conn, chunkSize)`:** Default `libpq` buffers the entire result set in client RAM before returning `PGresult`; chunked mode bounds memory while outperforming single-row mode.
- **Use Pipeline Mode (`PQenterPipelineMode` + `PQpipelineSync`) on high-RTT links:** Batches multiple `PQsendQueryParams` / `PQsendQueryPrepared` calls without waiting for each server response, slashing network latency across WANs.

### 3. Wire Protocol v3 Framing & Extended Query Lifecycle (Ch. 54)
- **Every v3 message (after Startup) is `1-byte tag + int32 big-endian length (inclusive of length) + payload`:** Simple Query (`Q`) is text-only and allows multi-statement strings; Extended Query (`Parse` -> `Bind` -> `Describe` -> `Execute` -> `Sync`) separates parsing, parameter binding, binary formats, and error-recovery boundaries.
- **Always recover from errors at `Sync` (`ReadyForQuery` status `'I'`/`'T'`/`'E'`):** After an `ErrorResponse`, the server ignores subsequent messages in the pipeline until the next `Sync` (`S`), then emits `ReadyForQuery`.
- **Parse structured `ErrorResponse` fields (`C` = SQLSTATE, `t` = table, `n` = constraint), never `M` human text.**

## Quick Connection URI & C Snippets

```text
# Hardened multi-host primary URI with direct TLS & keepalives
postgresql://app_rw@db1.internal:5432,db2.internal:5432/appdb?target_session_attrs=read-write&sslmode=verify-full&sslrootcert=system&sslnegotiation=direct&channel_binding=require&connect_timeout=5&application_name=api-svc
```

```c
// Parameterized query via libpq (safe against SQL injection; always PQclear(res)!)
const char *params[1] = { user_id_str };
PGresult *res = PQexecParams(conn, "SELECT email FROM users WHERE id = $1",
                             1, NULL, params, NULL, NULL, 0);
```

## References
- [Connection Strings, TLS/Direct ALPN, Multi-Host Failover & PG 19 OAuth](./references/libpq-connections-tls-and-oauth.md) — `sslmode` matrix, `sslnegotiation=direct`, `target_session_attrs`, `load_balance_hosts`, keepalives, and PG 19 `oauth_ca_file`/`PQAUTHDATA_OAUTH_BEARER_TOKEN_V2`.
- [`libpq` Async I/O, Pipeline Mode, Chunked Rows, `COPY` & Cancellation](./references/libpq-async-pipelining-and-copy.md) — `PQexecParams`, `PQsetChunkedRowsMode`, Pipeline Mode error recovery, `COPY` streaming, `PQcancelCreate`, and `PQgetThreadLock()`.
- [Frontend/Backend Wire Protocol v3 Architecture & Message Framing](./references/wire-protocol-v3-architecture.md) — Startup/TLS framing, Simple vs Extended Query (`Parse`/`Bind`/`Describe`/`Execute`/`Sync`), `ErrorResponse` fields, async `NotificationResponse`, and `CopyBoth` replication.
