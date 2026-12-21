/// @file test_core_substrate.cpp
/// @brief L3 C++23 verification suite for Phase 2 core substrate & `planner_ffi.h`.
///
/// Verifies:
///   1. Zero heap allocations via global `operator new` / `operator new[]` trap.
///   2. Byte-exact `ScratchArena` nested unwinding and 64-byte SIMD alignment.
///   3. `EpochArena` O(1) reset and monotonic generation counter.
///   4. `MatrixSoAView` (`std::mdspan`) contiguous row indexing.
///   5. Hard-constraint boolean firewall (NaN, Inf, lower/upper violations).
///   6. 5-stage epistemic/action separation (infeasible recommendations blocked).
///   7. `K < 2` comparative ranking rejection.
///   8. Spec §5.2 (Row R5): efficiency ratio `eta` vs. Net Value divergence.
///   9. Append-only `PlanRevisionDag` lineage and FNV-1a determinism.
///  10. `extern "C"` ABI (`planner_ffi.h`) round-trip under zero heap allocations.

#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <new>
#include <span>

#include "gravity/plan_core.hpp"
#include "planner_ffi.h"

namespace {

std::atomic<bool> g_forbid_heap{false};
std::atomic<std::uint64_t> g_heap_alloc_count{0};

struct ScopedNoHeapAllocations {
    ScopedNoHeapAllocations() noexcept {
        g_heap_alloc_count.store(0, std::memory_order_relaxed);
        g_forbid_heap.store(true, std::memory_order_release);
    }
    ~ScopedNoHeapAllocations() noexcept {
        g_forbid_heap.store(false, std::memory_order_release);
    }
    ScopedNoHeapAllocations(const ScopedNoHeapAllocations&) = delete;
    ScopedNoHeapAllocations& operator=(const ScopedNoHeapAllocations&) = delete;
};

int g_failures = 0;

void check(bool cond, const char* msg) noexcept {
    if (!cond) {
        std::fprintf(stderr, "[FAIL] %s\n", msg);
        ++g_failures;
    }
}

void nested_scratch_consumer(gravity::plan::ScratchArena scratch) noexcept {
    auto a = scratch.allocate<gravity::plan::Real>(32);
    check(a.has_value(), "nested scratch allocate<Real>(32) succeeds");
    if (a.has_value()) {
        const auto addr = reinterpret_cast<std::uintptr_t>(a->data());
        check((addr % gravity::plan::kSimdAlign) == 0, "ScratchArena output is 64-byte aligned");
        (*a)[0] = 42.0;
    }
}

}  // namespace

// Global operator new traps to prove zero dynamic allocations in hot paths.
void* operator new(std::size_t size) {
    if (g_forbid_heap.load(std::memory_order_acquire)) {
        g_heap_alloc_count.fetch_add(1, std::memory_order_relaxed);
        std::fprintf(stderr, "[FATAL] Unexpected heap allocation of %zu bytes inside zero-alloc hot path\n", size);
        std::abort();
    }
    void* p = std::malloc(size == 0 ? 1 : size);
    if (!p) {
        throw std::bad_alloc();
    }
    return p;
}

void operator delete(void* p) noexcept {
    std::free(p);
}

void operator delete(void* p, std::size_t) noexcept {
    std::free(p);
}

int main() {
    using namespace gravity::plan;

    // 1. Arena stack buffers (caller-owned, 64-byte aligned).
    alignas(kSimdAlign) std::array<std::byte, 16384> perm_buf{};
    alignas(kSimdAlign) std::array<std::byte, 16384> epoch_buf{};
    alignas(kSimdAlign) std::array<std::byte, 8192> scratch_buf{};

    {
        ScopedNoHeapAllocations guard;

        // 2. ScratchArena byte-exact unwind on pass-by-value return.
        ScratchArena scratch(scratch_buf);
        const std::byte* before_cursor = scratch.cursor();
        const std::size_t before_rem = scratch.remaining_bytes();
        nested_scratch_consumer(scratch);
        check(scratch.cursor() == before_cursor, "ScratchArena cursor unwinds byte-exact");
        check(scratch.remaining_bytes() == before_rem, "ScratchArena remaining_bytes restored");

        // Exhaustion returns PlanErrorCode::ArenaExhausted cleanly (no throw).
        auto too_big = scratch.allocate<Real>(100000);
        check(!too_big.has_value() && too_big.error().code == PlanErrorCode::ArenaExhausted,
              "ScratchArena exhaustion returns ArenaExhausted");

        // 3. EpochArena O(1) reset & generation counter.
        EpochArena epoch(epoch_buf);
        check(epoch.generation() == 1, "EpochArena starts at generation 1");
        auto mat_buf = epoch.allocate<Real>(2 * 4);
        check(mat_buf.has_value(), "EpochArena allocates 2x4 SoA matrix");
        MatrixSoAView mat(mat_buf->data(), 2, 4);
        mat[1, 3] = 99.5;
        check(feature_row(mat, 1)[3] == 99.5, "MatrixSoAView operator[i, j] matches feature_row");
        epoch.reset();
        check(epoch.generation() == 2, "EpochArena reset increments generation");
        check(epoch.remaining_bytes() == epoch_buf.size(), "EpochArena reset restores full capacity");

        // 4. Hard-constraint boolean firewall & 5-stage epistemic/action separation.
        const std::array<Real, 3> lower{10.0, 20.0, 5.0};
        const std::array<Real, 3> upper{50.0, 100.0, 40.0};
        const std::array<Real, 3> valid_x{12.0, 31.0, 5.0};
        const std::array<Real, 3> invalid_x{12.5, 16.67, 8.33};
        const std::array<Real, 3> nan_x{12.0, std::numeric_limits<Real>::quiet_NaN(), 5.0};

        auto ok_rep = check_box_and_finite(valid_x, lower, upper);
        check(ok_rep.has_value() && ok_rep->is_feasible && ok_rep->failing_index == -1,
              "valid candidate passes box firewall");

        auto bad_rep = check_box_and_finite(invalid_x, lower, upper);
        check(bad_rep.has_value() && !bad_rep->is_feasible && bad_rep->failing_index == 1,
              "lower-bound violating candidate rejected at index 1");

        auto nan_rep = check_box_and_finite(nan_x, lower, upper);
        check(nan_rep.has_value() && !nan_rep->is_feasible && nan_rep->non_finite_detected,
              "NaN candidate rejected by IEEE 754 firewall");

        const OptimizationRecommendation<int> bad_rec{.value = 1, .feasibility = bad_rep.value()};
        const auto bad_approval = approve_recommendation(bad_rec, 1);
        check(!bad_approval.has_value() && bad_approval.error().code == PlanErrorCode::HardConstraintViolation,
              "infeasible recommendation cannot be approved");

        const OptimizationRecommendation<int> good_rec{.value = 42, .feasibility = ok_rep.value()};
        const auto good_approval = approve_recommendation(good_rec, 1);
        check(good_approval.has_value(), "feasible recommendation approves cleanly");
        const auto executed = commit_for_execution(good_approval.value(), 2);
        check(executed.value == 42 && executed.execution_epoch == 2,
              "ApprovedDecision promotes to ExecutedAction");

        // 5. Comparative task gate (K < 2 rejected).
        check(!validate_comparison_cardinality(1).has_value() &&
                  validate_comparison_cardinality(1).error().code == PlanErrorCode::InsufficientAlternativesForComparison,
              "K=1 rejected for comparative ranking");
        check(validate_comparison_cardinality(2).has_value(), "K=2 accepted for comparative ranking");

        // 6. Spec §5.2 (Row R5): Efficiency Ratio (eta) vs Net Value divergence.
        const std::array<double, 2> yields{250.0, 18000.0};
        const std::array<double, 2> costs{100.0, 10000.0};
        std::array<gravity_efficiency_record_t, 2> eff_out{};
        const int32_t eff_rc = gravity_plan_eval_efficiency_vs_net_value(
            yields.data(), costs.data(), yields.size(), 1.0, eff_out.data());
        check(eff_rc == GRAVITY_PLAN_OK, "FFI efficiency vs net value returns OK");
        check(eff_out[0].efficiency_ratio > eff_out[1].efficiency_ratio,
              "micro option has higher efficiency ratio eta (2.50 > 1.80)");
        check(eff_out[1].net_value > eff_out[0].net_value,
              "full option has strictly higher Net Value ($8000 > $150)");

        // 7. Immutable append-only PlanRevisionDag in PermArena.
        PermArena perm(perm_buf);
        auto dag = PlanRevisionDag::create(perm, 8);
        check(dag.has_value(), "PlanRevisionDag created in PermArena");
        const std::array<uint8_t, 4> payload{'p', 'l', 'a', 'n'};
        const uint64_t h1 = gravity_plan_fnv1a64(payload.data(), payload.size());
        auto r1 = dag->append(h1, 0);
        auto r2 = dag->append(h1 ^ 0xFFULL, 1);
        check(r1.has_value() && r1->revision_id == 1 && r1->parent_revision_id == 0,
              "v1 baseline revision has parent 0");
        check(r2.has_value() && r2->revision_id == 2 && r2->parent_revision_id == 1,
              "v2 revision chains to v1 parent without overwriting history");
        check(dag->history().size() == 2 && dag->history()[0].assumptions_hash == h1,
              "v1 baseline remains immutable in PlanRevisionDag");

        // 8. C ABI round-trip checks.
        check(gravity_plan_abi_version() == GRAVITY_PLANNER_ABI_VERSION, "FFI ABI version matches");
        check(gravity_plan_validate_comparison_k(1) == GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES,
              "FFI K=1 returns INSUFFICIENT_ALTERNATIVES");
        gravity_feasibility_report_t ffi_rep{};
        check(gravity_plan_validate_box_constraints(valid_x.data(), lower.data(), upper.data(), 3, 1e-12, &ffi_rep) == GRAVITY_PLAN_OK &&
                  ffi_rep.is_feasible == 1,
              "FFI box constraint check passes on valid candidate");

        check(g_heap_alloc_count.load(std::memory_order_relaxed) == 0,
              "zero heap allocations occurred inside hot path");
    }

    if (g_failures > 0) {
        std::fprintf(stderr, "core_substrate: %d failure(s)\n", g_failures);
        return 1;
    }
    std::printf("core_substrate: all Phase 2 L3 checks passed (0 heap allocations)\n");
    return 0;
}
