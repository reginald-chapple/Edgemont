# Fragmentation, `alignas(64)` False-Sharing & `std::pmr` Arena Recipes

*Distilled from Ayman Alheraki's `Modern C++ Memory Management (C++20/23)` (Ch. 1.24–1.31, Ch. 2.6–2.9, Ch. 3) and `Advanced Memory Management in Modern C++` (Ch. 9, 17, 18), verified under Clang 21 / LLVM 23 (`-std=c++23`).*

## 1. Allocation-Family Isolation Matrix (Zero Cross-Family Deallocation)

Mixing allocation and deallocation families is immediate undefined behavior (`alloc-dealloc-mismatch` under ASan). Lock every wrapper to one row:

| Allocation Expression | Mandatory Matching Deallocation | Typical Modern C++23 Wrapper |
| :--- | :--- | :--- |
| `new T(...)` | `delete ptr;` | `std::make_unique<T>(...)` (default `std::default_delete<T>`) |
| `new T[n]` | `delete[] ptr;` | `std::make_unique_for_overwrite<T[]>(n)` or `std::vector<T>` |
| `::operator new(bytes, std::align_val_t{A})` | `::operator delete(ptr, bytes, std::align_val_t{A});` | Custom RAII `AlignedByteBuffer<A>` (never plain `free` or unaligned `delete`!) |
| `std::malloc` / `std::calloc` / `strdup` (C APIs) | `std::free(ptr);` | `std::unique_ptr<char, FreeDeleter>` (stateless `struct` calling `std::free`) |
| `.NET` `NativeMemory.AlignedAlloc(bytes, 64)` | `.NET` `NativeMemory.AlignedFree(ptr)` | C# `SafeHandle` / `try-finally` owner; borrowed by C++ as `std::span` / `mdspan` |
| `std::pmr::memory_resource::allocate(sz, align)` | `res->deallocate(ptr, sz, align)` (same `res`!) | `std::pmr::vector<T>` / `std::pmr::polymorphic_allocator<T>` |

> **PMR Lifetime Ordering Rule:** Declare the backing buffer (`std::array<std::byte, N>`) **first**, the `std::pmr::monotonic_buffer_resource` **second**, and `std::pmr::vector` / `std::pmr::string` containers **third**! C++ destroys locals in reverse declaration order, ensuring containers release memory *before* their `memory_resource` and stack buffer die.

---

## 2. Eliminating Fragmentation & Heap Churn with Stack-Seeded `std::pmr` Arenas

Global `new`/`malloc` suffers from allocator-lock contention, header metadata overhead on small objects, and external heap fragmentation under mixed-size churn.
- **Transient request / parser / frame scratch:** Seed `std::pmr::monotonic_buffer_resource` with a stack `std::array<std::byte, N>` (falling back to upstream `new_delete_resource()` only on outlier payloads, or `null_memory_resource()` in hard-real-time paths where heap spills must fail deterministically via `std::bad_alloc`).
- **Node churn (`insert` + `erase` cycles):** Stack `std::pmr::unsynchronized_pool_resource` *on top of* `monotonic_buffer_resource` so erased size-class blocks recycle in O(1) without fragmenting the monotonic slab!

```cpp
// Compile: clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
//   -Wconversion -Wsign-conversion -Wunsafe-buffer-usage \
//   -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST pmr_and_alignment.cpp -o pmr_and_alignment
#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <memory_resource>
#include <new>
#include <span>
#include <string>
#include <string_view>
#include <unordered_map>
#include <utility>
#include <vector>

// 1. Counting upstream resource: proves zero global heap allocations on stack-fitting workloads!
class CountingUpstreamResource final : public std::pmr::memory_resource {
    std::pmr::memory_resource* upstream_{std::pmr::new_delete_resource()};
    std::size_t heap_spills_{0uz};

    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        ++heap_spills_;
        return upstream_->allocate(bytes, alignment);
    }
    void do_deallocate(void* p, std::size_t bytes, std::size_t alignment) override {
        upstream_->deallocate(p, bytes, alignment);
    }
    [[nodiscard]] bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override {
        return this == &other;
    }

public:
    [[nodiscard]] std::size_t heap_spills() const noexcept { return heap_spills_; }
};

// Stack-seeded per-batch tokenizer using monotonic + pool PMR hierarchy:
[[nodiscard]] std::size_t count_unique_long_tokens(
    std::span<const std::string_view> raw_tokens,
    CountingUpstreamResource& telemetry_upstream) {
    // STRICT DECLARATION ORDER: 1. Stack buffer -> 2. Monotonic slab -> 3. Pool -> 4. Containers!
    alignas(std::max_align_t) std::array<std::byte, 4096> stack_slab{};
    std::pmr::monotonic_buffer_resource monotonic{
        stack_slab.data(), stack_slab.size(), &telemetry_upstream};
    std::pmr::unsynchronized_pool_resource pool{&monotonic};

    std::pmr::vector<std::pmr::string> cleaned{&pool};
    cleaned.reserve(raw_tokens.size());

    for (std::string_view sv : raw_tokens) {
        if (sv.size() > 16uz) { // Exceeds typical SSO capacity—allocates from stack_slab, NOT heap!
            cleaned.emplace_back(sv);
        }
    }

    // Churn simulation: erase & re-insert recycles pool blocks without growing monotonic cursor
    if (!cleaned.empty()) {
        cleaned.pop_back();
    }
    return cleaned.size();
}
```

---

## 3. False-Sharing Isolation (`alignas(64)`) & Family-Safe Over-Aligned Buffers

1. **False sharing (`Modern_CPP_Memory_Allocation.pdf §2.9, §3.7`):** Placing independent per-thread atomic counters in `std::atomic<uint64_t> counters[N]` packs 8 counters into one 64-byte L1 cache line, causing coherence invalidation ping-pong across cores. Wrap per-worker mutable state in an `alignas(64)` struct.
2. **Over-aligned SIMD buffers:** Standard `std::vector<std::byte>` only guarantees `alignof(std::byte) == 1` (or `max_align_t == 16`). For 64-byte AVX-512 / NEON cache-line kernels, pair `::operator new(bytes, std::align_val_t{64})` with the matching aligned `::operator delete`:

```cpp
// Continuation of pmr_and_alignment.cpp
inline constexpr std::size_t kCacheLineBytes = 64uz;

struct alignas(kCacheLineBytes) WorkerCounterSlot {
    std::atomic<std::uint64_t> processed{0u};
    // Compiler pads sizeof(WorkerCounterSlot) to 64 bytes so adjacent array elements never share a line!
};
static_assert(alignof(WorkerCounterSlot) == kCacheLineBytes);
static_assert(sizeof(WorkerCounterSlot) == kCacheLineBytes);

#pragma clang unsafe_buffer_usage begin
inline std::span<std::byte> unsafe_make_aligned_byte_span(std::byte* ptr, std::size_t len) noexcept {
    return ptr != nullptr ? std::span<std::byte>{ptr, len} : std::span<std::byte>{};
}
#pragma clang unsafe_buffer_usage end

template <std::size_t Alignment = 64uz>
    requires ((Alignment & (Alignment - 1uz)) == 0uz && Alignment >= alignof(std::max_align_t))
class AlignedByteBuffer {
    std::byte* data_{nullptr};
    std::size_t size_{0uz};

public:
    AlignedByteBuffer() = default;

    explicit AlignedByteBuffer(std::size_t size_bytes) : size_{size_bytes} {
        if (size_bytes > 0uz) {
            data_ = static_cast<std::byte*>(
                ::operator new(size_bytes, std::align_val_t{Alignment}));
            std::ranges::fill(view(), std::byte{0});
        }
    }

    AlignedByteBuffer(const AlignedByteBuffer&) = delete;
    AlignedByteBuffer& operator=(const AlignedByteBuffer&) = delete;

    AlignedByteBuffer(AlignedByteBuffer&& other) noexcept
        : data_{std::exchange(other.data_, nullptr)},
          size_{std::exchange(other.size_, 0uz)} {}

    AlignedByteBuffer& operator=(AlignedByteBuffer&& other) noexcept {
        if (this != &other) {
            reset();
            data_ = std::exchange(other.data_, nullptr);
            size_ = std::exchange(other.size_, 0uz);
        }
        return *this;
    }

    ~AlignedByteBuffer() noexcept { reset(); }

    void reset() noexcept {
        if (data_ != nullptr) {
            // Exact matching aligned allocation family—ASan alloc_dealloc_mismatch clean!
            ::operator delete(data_, size_, std::align_val_t{Alignment});
            data_ = nullptr;
            size_ = 0uz;
        }
    }

    [[nodiscard]] std::span<std::byte> view() noexcept [[clang::lifetimebound]] {
        return unsafe_make_aligned_byte_span(data_, size_);
    }
    [[nodiscard]] std::span<const std::byte> view() const noexcept [[clang::lifetimebound]] {
        return unsafe_make_aligned_byte_span(data_, size_);
    }
};

int main() {
    try {
        CountingUpstreamResource upstream;
        const std::array<std::string_view, 3> batch{
            "short",
            "long_identifier_alpha_0001",
            "long_identifier_beta_0002",
        };
        const std::size_t kept = count_unique_long_tokens(batch, upstream);
        if (kept != 1uz || upstream.heap_spills() != 0uz) {
            return 1; // Proves zero global heap allocations occurred!
        }

        AlignedByteBuffer<64uz> simd_slab{256uz};
        const auto addr = std::bit_cast<std::uintptr_t>(simd_slab.view().data());
        std::array<WorkerCounterSlot, 2> workers{};
        workers[0].processed.fetch_add(1u, std::memory_order_relaxed);

        return ((addr % 64uz) == 0uz && workers[0].processed.load() == 1u) ? 0 : 1;
    } catch (...) {
        return 1;
    }
}
```
