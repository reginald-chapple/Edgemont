# 7-Tier Allocation Matrix & Cycle-Free Ownership Topologies

*Distilled from Ayman Alheraki's `Modern C++ Memory Management (C++20/23)` (Ch. 1–2) and `Advanced Memory Management in Modern C++` (Ch. 4, 8, 10–11), verified under Clang 21 / LLVM 23 (`-std=c++23`).*

## 1. The 7-Tier Memory Allocation Decision Matrix

| Tier | Construct | Heap Allocs | Address Stable? | Choose When... | Signature Rule (Param / Return) |
| :---: | :--- | :---: | :---: | :--- | :--- |
| **1** | `T` (automatic value) | **0** | Scope-bound | Default single object, small struct, RAII handle | Take `const T&` / sink `T`; return `T` (NRVO) |
| **2** | `std::array<T, N>` | **0** | Scope-bound | Fixed `N` known at compile time (LUTs, small frames) | Borrow via `std::span<const T, N>` or `std::span<const T>` |
| **3** | `std::vector<T>` / `std::string` | **1** (amortized) | No (on growth) | Dynamic count; contiguous cache-friendly iteration | Borrow via `std::span<T>` / `std::string_view`; return `vector<T>` |
| **4** | `std::unique_ptr<T>` | **1** | **Yes** (pointee) | Polymorphic base, `Pimpl`, huge struct, C handle | Borrow via `T&` / `T*`; transfer via `unique_ptr<T>` by value |
| **5** | `T&`, `T*`, `std::span`, `zstring_view` | **0** | N/A (view) | Inspecting/mutating caller-owned data | Annotate view-returning methods `[[clang::lifetimebound]]` |
| **6** | `std::pmr` monotonic / pool | **0–k** chunks | Pool/arena-bound | High-frequency transient parsing, frames, node churn | Pass `std::pmr::memory_resource*` (non-null) into subsystem |
| **7** | `std::shared_ptr<T>` | **1** (`make_shared`) | **Yes** (pointee) | True non-hierarchical lifetime across async co-owners | Co-own via `shared_ptr<T>` by value; break cycles with `weak_ptr<T>` |

### Three High-Cost Anti-Patterns to Reject Immediately
1. **`std::shared_ptr` Everywhere:** Adds 16-byte fat pointers, atomic ref-count traffic on copies, control-block retention under lingering `weak_ptr`s, and leak risk from cycles—when 95% of subsystems have a single deterministic owner (`vector` or `unique_ptr`).
2. **Fragmented Per-Element Heap Pointers (`std::vector<std::unique_ptr<Row>>`):** Scatters objects across unrelated cache lines and stresses the global allocator lock; use `std::vector<Row>` (or `std::deque<Row>` when pointer stability across `push_back` is strictly required without `reserve`).
3. **Returning Raw Owning Pointers (`Widget* create_widget()`):** Hides ownership transfer and deallocation family (`delete` vs. `free` vs. pool); return `Widget` by value or `std::unique_ptr<Widget>`.

---

## 2. Case Study Topologies: Contiguous Index Trees & RAII Observers

### Topology A — Contiguous Flat-Index Tree (Zero Pointers, Zero Cycles, O(1) Teardown)
Instead of heap-allocating every tree node with parent/child pointers, store all nodes contiguously inside `std::vector<Node>` and represent links via strongly typed `uint32_t` indices (`kNone = UINT32_MAX`). Teardown frees **one** vector block, copying the tree is a trivial vector copy, and parent/child back-edges can never leak or dangle across `push_back`!

### Topology B — Leak-Free Event / Observer Registry (RAII `Subscription` Token)
Raw `std::vector<Observer*>` registries cause use-after-free the moment an observer dies early, while `std::vector<std::shared_ptr<Observer>>` leaks observers by keeping them alive forever. Return a move-only **`Subscription`** handle whose destructor unregisters its unique `uint64_t` slot ID automatically (or guarded by a `std::weak_ptr` alive flag if the bus itself may die first).

```cpp
// Compile: clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
//   -Wconversion -Wsign-conversion -Wunsafe-buffer-usage \
//   -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST topologies.cpp -o topologies
#include <algorithm>
#include <cstdint>
#include <functional>
#include <limits>
#include <memory>
#include <string>
#include <utility>
#include <vector>

// ============================================================================
// 1. Contiguous Index-Based Scene/Plan Tree (Zero Per-Node Heap Allocations)
// ============================================================================
struct NodeId {
    std::uint32_t index{std::numeric_limits<std::uint32_t>::max()};
    [[nodiscard]] constexpr bool valid() const noexcept {
        return index != std::numeric_limits<std::uint32_t>::max();
    }
    friend constexpr bool operator==(NodeId, NodeId) noexcept = default;
};

class FlatTree {
    struct Node {
        std::string label{};
        NodeId parent{};
        NodeId first_child{};
        NodeId next_sibling{};
    };
    std::vector<Node> nodes_{};

public:
    void reserve(std::size_t count) { nodes_.reserve(count); }

    [[nodiscard]] NodeId add_root(std::string label) {
        const NodeId id{static_cast<std::uint32_t>(nodes_.size())};
        nodes_.push_back(Node{.label = std::move(label)});
        return id;
    }

    [[nodiscard]] NodeId add_child(NodeId parent, std::string label) {
        const NodeId child_id{static_cast<std::uint32_t>(nodes_.size())};
        const NodeId prev_head = nodes_[parent.index].first_child;
        nodes_.push_back(Node{
            .label = std::move(label),
            .parent = parent,
            .first_child = NodeId{},
            .next_sibling = prev_head,
        });
        // Re-index into nodes_ AFTER push_back (never cache Node& across push_back!):
        nodes_[parent.index].first_child = child_id;
        return child_id;
    }

    [[nodiscard]] std::size_t count_children(NodeId parent) const noexcept {
        std::size_t count = 0uz;
        for (NodeId cur = nodes_[parent.index].first_child; cur.valid();
             cur = nodes_[cur.index].next_sibling) {
            ++count;
        }
        return count;
    }
};

// ============================================================================
// 2. Leak- & UAF-Free Observer Bus with Move-Only RAII Subscription Token
// ============================================================================
// Portable move-only callable wrapper (works even on libc++ versions lacking std::move_only_function):
template <class Arg>
class MoveOnlySlotFn {
    struct Concept {
        Concept() = default;
        Concept(const Concept&) = delete;
        Concept& operator=(const Concept&) = delete;
        Concept(Concept&&) = delete;
        Concept& operator=(Concept&&) = delete;
        virtual ~Concept() = default;
        virtual void invoke(Arg a) = 0;
    };
    template <class F>
    struct Model final : Concept {
        F fn;
        explicit Model(F&& f) : fn{std::move(f)} {}
        void invoke(Arg a) override { fn(a); }
    };
    std::unique_ptr<Concept> impl_{};

public:
    MoveOnlySlotFn() = default;
    template <class F>
        requires (!std::is_same_v<std::remove_cvref_t<F>, MoveOnlySlotFn> && std::invocable<F&, Arg>)
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- ergonomic lambda sink
    explicit(false) MoveOnlySlotFn(F&& f)
        : impl_{std::make_unique<Model<std::remove_cvref_t<F>>>(std::forward<F>(f))} {}

    void operator()(Arg a) const {
        if (impl_ != nullptr) {
            impl_->invoke(a);
        }
    }
};

class SignalBus {
    struct State {
        struct Entry {
            std::uint64_t id{0u};
            MoveOnlySlotFn<int> fn{};
        };
        std::uint64_t next_id{1u};
        std::vector<Entry> entries{};
    };
    // Internal shared state lets Subscription tokens safely unregister even if SignalBus died first!
    std::shared_ptr<State> state_{std::make_shared<State>()};

public:
    class [[nodiscard]] Subscription {
        std::weak_ptr<State> bus_{};
        std::uint64_t id_{0u};

    public:
        Subscription() = default;
        Subscription(std::weak_ptr<State> bus, std::uint64_t id) noexcept
            : bus_{std::move(bus)}, id_{id} {}

        Subscription(const Subscription&) = delete;
        Subscription& operator=(const Subscription&) = delete;

        Subscription(Subscription&& other) noexcept
            : bus_{std::move(other.bus_)}, id_{std::exchange(other.id_, 0u)} {}

        Subscription& operator=(Subscription&& other) noexcept {
            if (this != &other) {
                reset();
                bus_ = std::move(other.bus_);
                id_ = std::exchange(other.id_, 0u);
            }
            return *this;
        }

        ~Subscription() noexcept { reset(); }

        void reset() noexcept {
            if (id_ != 0u) {
                if (auto st = bus_.lock()) {
                    std::erase_if(st->entries, [id = id_](const State::Entry& e) noexcept {
                        return e.id == id;
                    });
                }
                id_ = 0u;
            }
        }
    };

    [[nodiscard]] Subscription subscribe(MoveOnlySlotFn<int> cb) {
        const std::uint64_t id = state_->next_id++;
        state_->entries.push_back(State::Entry{.id = id, .fn = std::move(cb)});
        return Subscription{state_, id};
    }

    void publish(int payload) {
        for (State::Entry& e : state_->entries) {
            e.fn(payload);
        }
    }
};

int main() {
    try {
        FlatTree tree;
        tree.reserve(4uz);
        const NodeId root = tree.add_root("engine");
        (void)tree.add_child(root, "audio");
        (void)tree.add_child(root, "video");

        SignalBus bus;
        int sum = 0;
        {
            auto move_only_tag = std::make_unique<int>(1);
            auto sub = bus.subscribe([&, tag = std::move(move_only_tag)](int v) noexcept {
                sum += v * (*tag);
            });
            bus.publish(10); // sum == 10
        } // 'sub' destructor automatically unregisters dangling [&sum] callback!
        bus.publish(99);     // Safely ignored—zero UAF!

        return (tree.count_children(root) == 2uz && sum == 10) ? 0 : 1;
    } catch (...) {
        return 1;
    }
}
```
