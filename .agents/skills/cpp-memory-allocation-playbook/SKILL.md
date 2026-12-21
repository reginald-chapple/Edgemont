---
name: cpp-memory-allocation-playbook
description: >-
  Guides prescriptive C++20/23 memory allocation decisions, ownership topologies,
  fragmentation avoidance, alignment, and PMR arena engineering synthesized from
  Ayman Alheraki's Modern C++ Memory Management (C++20/23) and Advanced Memory
  Management in Modern C++ (2nd Ed.): the 7-tier allocation hierarchy ("prefer no
  explicit allocation"), API ownership signature encoding, cycle-free tree/graph
  and observer topologies, strict allocation-family isolation, alignas(64)
  false-sharing elimination, and stack-backed std::pmr monotonic/pool arenas.
  Use whenever choosing containers or smart pointers, designing object graphs,
  eliminating heap churn/fragmentation, or reviewing C++ memory architecture.
---

# Modern C++23 Memory Allocation Hierarchy & Ownership Playbook

Prescriptive allocation strategy, ownership-topology modeling, and cache/arena engineering distilled from **Ayman Alheraki — *Modern C++ Memory Management: Best Practices, Performance, and Advanced Allocation Strategies (C++20 / C++23)*** and ***Advanced Memory Management in Modern C++ (2nd Ed.)***, aligned with **`D4296R0`** cycle-free invariants.

> **Scope Distinction:** Use **`cpp-memory-allocation-playbook`** to decide *how and where* objects are allocated, structured into graphs/observers, and pooled across lifetimes. Use **`cpp-raii-move-semantics-and-smart-pointers`** for Rule-of-Zero/Five special-member mechanics and `std::out_ptr`, **`cpp-safe-coding-profiles`** for the 5 safety profiles (`init`/`type`/`bounds`/`lifetime`/`arithmetic`), and **`cpp-safe-memory-reclamation-schemes`** for lock-free concurrent reclamation (`QSBR`/Hazard Pointers).

## Core Memory Engineering Rules

### 1. The 7-Tier Allocation Decision Hierarchy ("Prefer No Explicit Allocation")
Ask *"What owns this object's lifetime?"* before *"How do I allocate?"*, and pick the **lowest tier** that works:
1. **Tier 1 — Local Automatic Value / NRVO (`T`):** Default for single objects and return values (zero heap cost, zero fragmentation, deterministic scope teardown).
2. **Tier 2 — Fixed Inline Array (`std::array<T, N>`):** Compile-time element counts; inline inside parent struct/stack.
3. **Tier 3 — Contiguous Owning Containers (`std::vector<T>`, `std::string`):** Default dynamic collection; call `.reserve(n)` ahead of loops and `.emplace_back(...)` to construct in place.
4. **Tier 4 — Exclusive Dynamic Owner (`std::unique_ptr<T>`):** Polymorphic bases, `Pimpl`, large stack-unfriendly payloads, or C handles (`std::make_unique`, stateless `struct` deleters).
5. **Tier 5 — Non-Owning Borrows (`T&`, `const T&`, `T*`, `std::span<T>`, `std::mdspan`, `std::string_view`, `zstring_view`):** Function inputs that do not retain ownership.
6. **Tier 6 — Scoped Arenas & Pools (`std::pmr`):** High-frequency request/frame scratch (`pmr::monotonic_buffer_resource`) or fixed-size churn (`pmr::unsynchronized_pool_resource`).
7. **Tier 7 — True Shared Ownership (`std::shared_ptr<T>` — Last Resort):** Independent async co-owners only; **never** use `shared_ptr` out of convenience when a single owner exists.

### 2. Real-World Ownership Topologies & Anti-Patterns
- **Trees & graphs:** Prefer a **flat contiguous `std::vector<Node>` + `uint32_t` index handles** (best locality, trivial copy/serialize, zero leaks). When node address stability is required, own children downward via `std::unique_ptr<Node>` and point upward via non-owning `Node*`—**never** pair `shared_ptr` parent + `shared_ptr` child.
- **Observer / event listeners:** Never store raw `Observer*` without deterministic unregistration; return a move-only RAII `Subscription` token or store pruned `std::weak_ptr<Observer>` entries.
- **Configuration & pipelines:** Pass `const Config&` (or immutable `std::shared_ptr<const Config>` across hot-reloading worker threads)—never mutable global raw `Config*`. Replace per-record `vector<unique_ptr<Row>>` allocations with contiguous `vector<Row>` / SoA buffers.

### 3. Allocation-Family Isolation, Alignment & Fragmentation Control
- **Strict family pairing:** Never cross-deallocate between `new`/`delete`, `new[]`/`delete[]`, `malloc`/`free`, or over-aligned `::operator new(sz, std::align_val_t{A})` / `::operator delete(p, std::align_val_t{A})`.
- **Cache lines & arenas:** Isolate independent per-thread write counters with `alignas(64)` to prevent false sharing; absorb small-object parsing/AST/temporary bursts in stack-seeded `std::pmr::monotonic_buffer_resource`.

## Verification Commands

```sh
# Compile & run under ASan + UBSan + strict allocation-mismatch / leak detection
ASAN_OPTIONS=alloc_dealloc_mismatch=1:detect_stack_use_after_return=1:detect_leaks=1 \
clang++ -std=c++23 -O1 -g -fno-omit-frame-pointer -fsanitize=address,undefined \
  -Wall -Wextra -Wpedantic -Werror -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_DEBUG \
  app.cpp -o app_san && ./app_san
```

## References
- [7-Tier Allocation Matrix & Cycle-Free Ownership Topologies](./references/allocation-hierarchy-and-ownership-topologies.md) — Selection matrix, API signature rules, flat-index vs. `unique_ptr` trees, and RAII `Subscription` observers.
- [Fragmentation, `alignas(64)` False-Sharing & `std::pmr` Arena Recipes](./references/fragmentation-alignment-and-pmr-arenas.md) — Allocation-family pairing table, stack-seeded `monotonic_buffer_resource` + pool recycling, and aligned RAII buffers.
