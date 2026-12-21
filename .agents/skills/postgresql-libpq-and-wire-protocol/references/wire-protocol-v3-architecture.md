# Frontend/Backend Wire Protocol v3 Architecture & Message Framing

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 54 Frontend/Backend Protocol* and *Appendix E.1.3.6 Libpq*).

## 1. Connection Startup & Framing

1. **Optional TLS upgrade:**
   - **Classic:** Client sends 8-byte `SSLRequest` (`len=8, code=80877103`); server replies `'S'` (start TLS) or `'N'` (refused).
   - **Direct TLS (modern):** Client opens TLS immediately with ALPN `postgresql`—server detects TLS ClientHello directly (saves 1 RTT).
2. **`StartupMessage` (no 1-byte type tag!):** `int32 length` + `int32 protocol_version (0x00030000 for 3.0)` + null-terminated `key\0val\0` pairs (`user`, `database`, `application_name`, runtime GUCs) + final `\0`.
3. **Authentication exchange:** Server replies with `Authentication*` (`'R'`) — e.g., `AuthenticationSASL` (`SCRAM-SHA-256` / `SCRAM-SHA-256-PLUS` / `OAUTHBEARER`) -> `AuthenticationOk` (code `0`), followed by `ParameterStatus` (`'S'`) messages, `BackendKeyData` (`'K'`, PID + secret key for cancellation), and `ReadyForQuery` (`'Z'`).

### Standard Message Frame (All Post-Startup Messages)
```text
+---------------+-----------------------+-----------------------+
| 1-byte Tag    | int32 Length (BE)     | Payload (Length - 4)  |
+---------------+-----------------------+-----------------------+
```
*(All integers on the wire are big-endian / network byte order.)*

## 2. Simple Query vs. Extended Query Protocol

| Aspect | Simple Query (`'Q'`) | Extended Query (`'P'`/`'B'`/`'D'`/`'E'`/`'S'`) |
|---|---|---|
| Multiple statements per message? | Yes (implicit transaction unless explicit `BEGIN`) | No (strictly 1 statement per `Parse`) |
| Parameter binding? | No (SQL text only) | Yes (typed, text or binary, out-of-band) |
| Prepared statement reuse? | No | Yes (named prepared statements + portals) |
| Pipelining? | No | Yes (multiple `Parse`/`Bind`/`Execute` before `Sync`) |

### Extended Query Flow
1. **`Parse` (`'P'`):** SQL string + statement name (`""` = unnamed) + optional parameter OIDs -> server replies `ParseComplete` (`'1'`).
2. **`Bind` (`'B'`):** Binds statement to a portal (`""` = unnamed) with parameter format codes, values, and result format codes -> server replies `BindComplete` (`'2'`).
3. **`Describe` (`'D'`):** Optional; asks server for `ParameterDescription` (`'t'`) and `RowDescription` (`'T'`) or `NoData` (`'n'`).
4. **`Execute` (`'E'`):** Runs portal up to `max_rows` (`0` = all rows) -> server streams `DataRow` (`'D'`) messages followed by `CommandComplete` (`'C'`) or `PortalSuspended` (`'s'`).
5. **`Sync` (`'S'`):** Commits implicit transaction (if not inside `BEGIN`), resets error state, flushes server output, and emits `ReadyForQuery` (`'Z'`) with transaction status:
   - `'I'` = Idle (not in transaction)
   - `'T'` = In transaction block
   - `'E'` = In failed transaction block (only `ROLLBACK` / `ROLLBACK TO SAVEPOINT` succeeds)

## 3. Asynchronous & Diagnostic Server Messages

A driver/proxy must be prepared to receive these messages **at any point** between regular responses:
- **`NotificationResponse` (`'A'`):** Async `LISTEN`/`NOTIFY` delivery (`int32 pid`, channel string, payload string).
- **`NoticeResponse` (`'N'`):** Non-fatal warnings/notices (`WARNING`, `NOTICE`, `INFO`).
- **`ParameterStatus` (`'S'`):** Runtime GUC change (e.g., `TimeZone`, `search_path`, `in_hot_standby`).
- **`ErrorResponse` (`'E'`):** Key-value field list ending in `\0`:
  - `'S'` / `'V'` = Severity (`ERROR`, `FATAL`, `PANIC`)
  - **`'C'` = 5-char `SQLSTATE` code** (always branch on this!)
  - `'M'` = Primary message; `'D'` = Detail; `'H'` = Hint
  - `'s'` = Schema; `'t'` = Table; `'c'` = Column; `'n'` = Constraint name
- **Protocol Grease (PG 19):** Protocol parameter reservations exist for compatibility testing—custom drivers/poolers must gracefully ignore unrecognized startup/parameter-status negotiations per protocol rules rather than crashing.
