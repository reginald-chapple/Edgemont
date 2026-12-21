# Connection Strings, TLS/Direct ALPN, Multi-Host Failover & PG 19 OAuth

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 32.1 Database Connection Control Functions* and *Appendix E.1.3.6 Libpq*).

## 1. TLS `sslmode` & `sslnegotiation` Matrix

| `sslmode` | Encrypted? | Verifies CA? | Verifies Hostname? | Verdict |
|---|---|---|---|---|
| `disable` | No | No | No | Local loopback/dev only |
| `prefer` *(default)* | Best-effort | No | No | **Insecure** (silent downgrade to plaintext!) |
| `require` | Yes | No | No | Vulnerable to active MITM |
| `verify-ca` | Yes | Yes | No | Vulnerable to rogue cert from same CA |
| **`verify-full`** | **Yes** | **Yes** | **Yes** | **Production standard!** |

- **`sslrootcert=system`:** Uses the OS trust store (requires `sslmode=verify-full`).
- **`sslnegotiation=direct`:** Initiates TLS directly on TCP connect with ALPN `postgresql` (skips the legacy 8-byte `SSLRequest` round-trip, cutting connect latency by 1 RTT on TLS 1.3!).
- **`channel_binding=require`:** Binds `SCRAM-SHA-256-PLUS` authentication to the TLS server certificate, preventing credential-relay MITM attacks.

## 2. Multi-Host Routing, Load Balancing & Timeouts

```text
postgresql://app_ro@s1.internal,s2.internal,s3.internal/appdb?target_session_attrs=prefer-standby&load_balance_hosts=random&connect_timeout=3&keepalives=1&keepalives_idle=30&keepalives_interval=10&keepalives_count=3
```

| `target_session_attrs` | Behavior |
|---|---|
| `read-write` | Connects only to a primary (not in recovery, `default_transaction_read_only = off`) |
| `read-only` | Connects only to a read-only session/standby |
| `primary` | Connects only to a server not in recovery |
| `standby` | Connects only to a server in recovery (hot standby) |
| `prefer-standby` | Tries standbys first; falls back to primary if no standby is reachable |

- **`load_balance_hosts=random`:** Shuffles host list (and resolved DNS A/AAAA records) per connection attempt for even read-replica distribution.
- **Always set `application_name`** so `pg_stat_activity` and logs identify the calling service immediately.

## 3. OAuth 2.0 Client Configuration (PG 19)

| Parameter / Env Var | Purpose |
|---|---|
| `oauth_issuer` | Exact HTTPS issuer URL matching the server's `pg_hba.conf` `issuer` and OIDC discovery document |
| `oauth_client_id` / `oauth_client_secret` | OAuth client credentials |
| `oauth_scope` | Requested scopes (space-separated) |
| `oauth_ca_file` / `PGOAUTHCAFILE` *(PG 19)* | Alternate CA bundle for HTTPS requests to the OAuth provider (default: curl's built-in store) |
| `PGOAUTHDEBUG` *(PG 19)* | Granular OAuth debug flags (`UNSAFE` enables full output including sensitive tokens—never in prod!) |

- **Custom C OAuth flows (PG 19):** Register an authdata hook using **`PQAUTHDATA_OAUTH_BEARER_TOKEN_V2`** (replaces v1)—receives precomputed issuer ID and lets the hook return structured error details back to `libpq`.
