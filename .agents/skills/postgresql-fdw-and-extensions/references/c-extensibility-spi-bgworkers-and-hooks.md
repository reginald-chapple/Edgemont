# C Extensibility: SPI, Background Workers, Shared Memory & PG 19 Hooks

Reference distilled from **PostgreSQL 19.0 Documentation** (*Ch. 45 SPI*, *Ch. 46 Background Workers*, *Ch. 58 Writing an FDW*, *Ch. 63 Index AM*, and *Appendix E.1 Release 19*).

## 1. PostgreSQL 19 C Extension Compatibility Changes

When writing or porting C extensions to **PostgreSQL 19**:
1. **C11 required:** PostgreSQL 19 requires a C11 compiler (upgraded from C99) and supports standard C23/C++ attributes.
2. **Simplified Shared Memory (`ShmemRequestStruct()`):** New helper replaces error-prone manual `RequestAddinShmemSpace()` + `ShmemInitStruct()` boilerplate inside `shmem_request_hook` / `shmem_startup_hook` (old functions remain for compatibility).
3. **Static `IndexAmRoutines`:** Custom Index Access Method handlers must now return a pointer to a **`static const IndexAmRoutines`** struct rather than a `palloc`'d copy!
4. **Updated Planner Hooks:**
   - Removed `get_relation_info_hook` -> migrate to **`build_simple_rel_hook`**.
   - New planner lifecycle hooks: **`planner_setup_hook`**, **`planner_shutdown_hook`**, **`joinrel_setup_hook`**, and **`join_path_setup_hook`**.
5. **Typedef cleanup:** Internal `bit*` typedefs migrated to standard `uint*` (`uint8`/`uint16`/`uint32`).

## 2. Server Programming Interface (SPI — Ch. 45)

SPI lets C functions execute SQL inside the current transaction:
```c
if (SPI_connect() != SPI_OK_CONNECT)
    elog(ERROR, "SPI_connect failed");

int ret = SPI_execute("SELECT count(*) FROM app.orders", true, 1);
if (ret != SPI_OK_SELECT)
    elog(ERROR, "SPI_execute failed: %d", ret);
/* Read SPI_tuptable->vals[0] ... */

SPI_finish();
```
- **Memory contexts:** SPI allocates results in its own `SPI Proc` context, freed on `SPI_finish()`! Copy return values into the caller's memory context (`SPI_palloc` / `MemoryContextSwitchTo`) before calling `SPI_finish()`.
- Pass `read_only = true` whenever the query doesn't write—skips command-counter increments and snapshot updates.

## 3. Background Workers (Ch. 46)

Register static workers in `_PG_init()` (requires `shared_preload_libraries`) via `RegisterBackgroundWorker(&worker)`, or dynamic workers at runtime via `RegisterDynamicBackgroundWorker()`.
- Always check `CHECK_FOR_INTERRUPTS()`, handle `SIGTERM` gracefully, and use `WaitLatch()` instead of `sleep()` so server shutdown isn't delayed.
- **PG 19 enhancement:** Background workers can now be configured to **terminate automatically before database-level operations** (such as `DROP DATABASE` or `CREATE DATABASE ... TEMPLATE`), preventing background workers from blocking admin DDL.

## 4. Custom Foreign Data Wrappers (Ch. 58)

A read-only FDW implements an `FdwRoutine` struct with 5 core callbacks:
1. `GetForeignRelSize` — Estimate row count & width.
2. `GetForeignPaths` — Construct `ForeignPath`(s) with startup/total costs.
3. `GetForeignPlan` — Produce the `ForeignScan` plan node.
4. `BeginForeignScan` / `IterateForeignScan` / `ReScanForeignScan` / `EndForeignScan` — Stream tuples into `TupleTableSlot`.
Add `AddForeignUpdateTargets` + `ExecForeignInsert`/`Update`/`Delete` for writable FDWs, and `GetForeignJoinPaths` / `GetForeignUpperPaths` for join/aggregate pushdown.
