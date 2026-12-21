# `libpq` Async I/O, Pipeline Mode, Chunked Rows, `COPY` & Cancellation

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 32.3–32.9* and *Appendix E.1.3.6 Libpq*).

## 1. Safe Parameterized Execution & Result Lifecycle

- **Always use `PQexecParams()` or `PQprepare()` + `PQexecPrepared()`:** Never format values into SQL strings.
- **Check `PQresultStatus(res)`** (`PGRES_TUPLES_OK` for `SELECT`/`RETURNING`, `PGRES_COMMAND_OK` for DML without `RETURNING`), inspect structured errors via `PQresultErrorField(res, PG_DIAG_SQLSTATE)`, and **always call `PQclear(res)`** to avoid memory leaks.
- **Binary vs. text format (`resultFormat` / `paramFormats`):** Text (`0`) is portable and self-describing; binary (`1`) avoids text encode/decode overhead for large `bytea`, arrays, or numeric arrays (integers are big-endian network byte order).

## 2. Non-Blocking Async I/O & Chunked Row Retrieval

Integrate `libpq` into `epoll`/`kqueue`/`poll` event loops via `PQsocket(conn)` and `PQsetnonblocking(conn, 1)`:
1. Issue query with `PQsendQueryParams(...)`.
2. Call `PQflush(conn)` until it returns `0` (poll for writability when `1`).
3. When socket is readable, call `PQconsumeInput(conn)`.
4. While `!PQisBusy(conn)`, drain all `PGresult*` objects with `PQgetResult(conn)` until it returns `NULL`!

### Bounding Client Memory (`PQsetChunkedRowsMode`)
```c
PQsendQueryParams(conn, "SELECT * FROM large_export", 0, NULL, NULL, NULL, NULL, 0);
PQsetChunkedRowsMode(conn, 1000);  // Receive at most 1000 rows per PGresult!
while ((res = PQgetResult(conn)) != NULL) {
    /* Status is PGRES_TUPLES_CHUNK for intermediate chunks, PGRES_TUPLES_OK at end */
    PQclear(res);
}
```

## 3. Pipeline Mode (High-Throughput Batching — Ch. 32.5)

Pipeline mode lets a client dispatch N queries back-to-back over TCP without waiting for each response:
```c
PQenterPipelineMode(conn);
for (int i = 0; i < N; i++) {
    PQsendQueryPrepared(conn, "ins_event", 2, params[i], NULL, NULL, 0);
}
PQpipelineSync(conn);  // Marks sync boundary & flushes buffer

// Drain N results + 1 PGRES_PIPELINE_SYNC marker (each query ends with a NULL PGresult!)
while ((res = PQgetResult(conn)) != NULL || PQpipelineStatus(conn) != PQ_PIPELINE_OFF) {
    ...
}
PQexitPipelineMode(conn);
```
- **Error recovery in pipeline mode:** If query $k$ fails, queries $k+1 \dots N$ return `PGRES_PIPELINE_ABORTED` until the `PGRES_PIPELINE_SYNC` marker clears the aborted state.
- **Deadlock rule:** On huge pipelines, always use non-blocking I/O and interleave reading (`PQconsumeInput`/`PQgetResult`) with writing (`PQflush`) so TCP send/receive buffers don't deadlock!

## 4. `COPY` Streaming, Cancellation & Threading

- **`COPY FROM STDIN`:** After `PGRES_COPY_IN`, stream chunks via `PQputCopyData(conn, buf, len)`, terminate with `PQputCopyEnd(conn, NULL)` (or pass an error string to abort), then call `PQgetResult(conn)` to confirm `PGRES_COMMAND_OK`.
- **`COPY TO STDOUT`:** After `PGRES_COPY_OUT`, loop `PQgetCopyData(conn, &buf, 0)` and `PQfreemem(buf)` until `-1`, then drain `PQgetResult(conn)`.
- **Non-blocking cancellation (preferred over legacy `PQcancel`):** Use `PQcancelCreate(conn)` + `PQcancelStart` / `PQcancelPoll` (or `PQcancelBlocking`) + `PQcancelFinish`—supports encrypted TLS connections cleanly!
- **Thread safety:** One `PGconn*` must only be used by **one thread at a time** (separate `PGconn*` per thread is safe). PG 19 adds `PQgetThreadLock()` to inspect the active thread-locking callback.
