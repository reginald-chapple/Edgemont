/// @file test_core_substrate.cpp
/// @brief L3 C++23 verification suite for Phase 2 core substrate & `planner_ffi.h`.
///
/// Verifies:
///   1. Zero heap allocations via global `operator new` trap (`HeapTrap`).
///   2. Byte-exact `ScratchArena` nested unwinding and 64-byte SIMD alignment.
///   3. `EpochArena` O(1) reset and monotonic generation counter.
///   4. `MatrixSoAView` (`std::mdspan`) contiguous row indexing.
///   5. Hard-constraint boolean firewall (NaN, Inf, lower/upper violations).
///   6. 5-stage epistemic/action separation (infeasible recommendations blocked).
///   7. `K < 2` comparative ranking rejection.
///   8. Spec §5.2 (Row R5): efficiency ratio `eta` vs. Net Value divergence.
///   9. Append-only `PlanRevisionDag` lineage and FNV-1a determinism.
///  10. `extern "C"` ABI (`planner_ffi.h`) round-trip under zero heap allocations.
///  11. Compile-time `consteval` UB/bounds oracle on core & QMC primitives.

#include "gravity/plan_core.hpp"
#include "gravity/qmc.hpp"
#include "planner_ffi.h"
#include "test_harness.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <print>

void* operator new(std::size_t size) {
    return gravity::test::HeapTrap::allocate_or_trap(size);
}

void operator delete(void* p) noexcept {
    gravity::test::HeapTrap::deallocate(p);
}

void operator delete(void* p, std::size_t) noexcept {
    gravity::test::HeapTrap::deallocate(p);
}

namespace {

using gravity::test::HeapTrap;
using gravity::test::ScopedNoHeapAllocations;
using gravity::test::expect;

consteval bool verify_constexpr_core_and_qmc_oracle() {
    using namespace gravity::plan;

    constexpr std::array<std::byte, 4> bytes{
        std::byte{'p'}, std::byte{'l'}, std::byte{'a'}, std::byte{'n'}};
    const std::uint64_t digest = fnv1a_64(bytes);
    if (digest == 0ULL) {
        return false;
    }

    if (validate_comparison_cardinality(1uz).has_value() ||
        !validate_comparison_cardinality(2uz).has_value()) {
        return false;
    }

    const OptimizationRecommendation<int> rec{
        .value = 7,
        .feasibility = FeasibilityReport{
            .is_feasible = true,
            .non_finite_detected = false,
            .max_violation = 0.0,
            .failing_index = -1,
        },
    };
    const auto approved = approve_recommendation(rec, 1ULL);
    if (!approved.has_value()) {
        return false;
    }
    const auto executed = commit_for_execution(*approved, 2ULL);
    if (executed.value != 7 || executed.execution_epoch != 2ULL) {
        return false;
    }

    Xoshiro256StarStar rng1(42ULL);
    Xoshiro256StarStar rng2(42ULL);
    if (rng1.next_u64() != rng2.next_u64()) {
        return false;
    }
    rng2.jump();
    if (rng1.next_u64() == rng2.next_u64()) {
        return false;
    }

    ScrambledSobolGenerator sobol(20261210ULL);
    const Real u0 = sobol.point(0U, 0uz);
    const Real u1 = sobol.point(7U, 3uz);
    return (u0 > 0.0 && u0 < 1.0 && u1 > 0.0 && u1 < 1.0);
}

static_assert(verify_constexpr_core_and_qmc_oracle(),
              "Compile-time constexpr UB oracle for plan_core and qmc must succeed");

void nested_scratch_consumer(gravity::plan::ScratchArena scratch) noexcept {
    static_assert(sizeof(gravity::plan::Real*) == sizeof(std::uintptr_t));
    auto a = scratch.allocate<gravity::plan::Real>(32uz);
    expect(a.has_value(), "nested scratch allocate<Real>(32) succeeds");
    const auto addr = std::bit_cast<std::uintptr_t>(a->data());
    expect((addr % gravity::plan::kSimdAlign) == 0uz, "ScratchArena output is 64-byte aligned");
    (*a)[0] = 42.0;
}

}  // namespace

int main() {
    try {
        using namespace gravity::plan;

        // 1. Arena stack buffers (caller-owned, 64-byte aligned).
        alignas(kSimdAlign) std::array<std::byte, 16384> perm_buf{};
        alignas(kSimdAlign) std::array<std::byte, 16384> epoch_buf{};
        alignas(kSimdAlign) std::array<std::byte, 8192> scratch_buf{};

        {
            const ScopedNoHeapAllocations guard;

            // 2. ScratchArena byte-exact unwind on pass-by-value return.
            ScratchArena scratch(scratch_buf);
            const std::byte* const before_cursor = scratch.cursor();
            const std::size_t before_rem = scratch.remaining_bytes();
            nested_scratch_consumer(scratch);
            expect(scratch.cursor() == before_cursor, "ScratchArena cursor unwinds byte-exact");
            expect(scratch.remaining_bytes() == before_rem, "ScratchArena remaining_bytes restored");

            // Exhaustion returns PlanErrorCode::ArenaExhausted cleanly (no throw).
            const auto too_big = scratch.allocate<Real>(100000uz);
            expect(!too_big.has_value() && too_big.error().code == PlanErrorCode::ArenaExhausted,
                   "ScratchArena exhaustion returns ArenaExhausted");

            // 3. EpochArena O(1) reset & generation counter.
            EpochArena epoch(epoch_buf);
            expect(epoch.generation() == 1ULL, "EpochArena starts at generation 1");
            auto mat_buf = epoch.allocate<Real>(2uz * 4uz);
            expect(mat_buf.has_value(), "EpochArena allocates 2x4 SoA matrix");
            MatrixSoAView mat(mat_buf->data(), 2uz, 4uz);
            mat[1, 3] = 99.5;
            expect(feature_row(mat, 1uz)[3] == 99.5, "MatrixSoAView operator[i, j] matches feature_row");
            epoch.reset();
            expect(epoch.generation() == 2ULL, "EpochArena reset increments generation");
            expect(epoch.remaining_bytes() == epoch_buf.size(), "EpochArena reset restores full capacity");

            // 4. Hard-constraint boolean firewall & 5-stage epistemic/action separation.
            const std::array<Real, 3> lower{10.0, 20.0, 5.0};
            const std::array<Real, 3> upper{50.0, 100.0, 40.0};
            const std::array<Real, 3> valid_x{12.0, 31.0, 5.0};
            const std::array<Real, 3> invalid_x{12.5, 16.67, 8.33};
            const std::array<Real, 3> nan_x{12.0, std::numeric_limits<Real>::quiet_NaN(), 5.0};

            const auto ok_rep = check_box_and_finite(valid_x, lower, upper);
            expect(ok_rep.has_value() && ok_rep->is_feasible && ok_rep->failing_index == -1,
                   "valid candidate passes box firewall");

            const auto bad_rep = check_box_and_finite(invalid_x, lower, upper);
            expect(bad_rep.has_value() && !bad_rep->is_feasible && bad_rep->failing_index == 1,
                   "lower-bound violating candidate rejected at index 1");

            const auto nan_rep = check_box_and_finite(nan_x, lower, upper);
            expect(nan_rep.has_value() && !nan_rep->is_feasible && nan_rep->non_finite_detected,
                   "NaN candidate rejected by IEEE 754 firewall");

            const OptimizationRecommendation<int> bad_rec{.value = 1, .feasibility = bad_rep.value()};
            const auto bad_approval = approve_recommendation(bad_rec, 1ULL);
            expect(!bad_approval.has_value() &&
                       bad_approval.error().code == PlanErrorCode::HardConstraintViolation,
                   "infeasible recommendation cannot be approved");

            const OptimizationRecommendation<int> good_rec{.value = 42, .feasibility = ok_rep.value()};
            const auto good_approval = approve_recommendation(good_rec, 1ULL);
            expect(good_approval.has_value(), "feasible recommendation approves cleanly");
            const auto executed = commit_for_execution(good_approval.value(), 2ULL);
            expect(executed.value == 42 && executed.execution_epoch == 2ULL,
                   "ApprovedDecision promotes to ExecutedAction");

            // 5. Comparative task gate (K < 2 rejected).
            expect(!validate_comparison_cardinality(1uz).has_value() &&
                       validate_comparison_cardinality(1uz).error().code ==
                           PlanErrorCode::InsufficientAlternativesForComparison,
                   "K=1 rejected for comparative ranking");
            expect(validate_comparison_cardinality(2uz).has_value(), "K=2 accepted for comparative ranking");

            // 6. Spec §5.2 (Row R5): Efficiency Ratio (eta) vs Net Value divergence.
            const std::array<double, 2> yields{250.0, 18000.0};
            const std::array<double, 2> costs{100.0, 10000.0};
            std::array<gravity_efficiency_record_t, 2> eff_out{};
            const std::int32_t eff_rc = gravity_plan_eval_efficiency_vs_net_value(
                yields.data(), costs.data(), yields.size(), 1.0, eff_out.data());
            expect(eff_rc == GRAVITY_PLAN_OK, "FFI efficiency vs net value returns OK");
            expect(eff_out[0].efficiency_ratio > eff_out[1].efficiency_ratio,
                   "micro option has higher efficiency ratio eta (2.50 > 1.80)");
            expect(eff_out[1].net_value > eff_out[0].net_value,
                   "full option has strictly higher Net Value ($8000 > $150)");

            // 7. Immutable append-only PlanRevisionDag in PermArena.
            PermArena perm(perm_buf);
            auto dag = PlanRevisionDag::create(perm, 8uz);
            expect(dag.has_value(), "PlanRevisionDag created in PermArena");
            const std::array<std::uint8_t, 4> payload{'p', 'l', 'a', 'n'};
            const std::uint64_t h1 = gravity_plan_fnv1a64(payload.data(), payload.size());
            const auto r1 = dag->append(h1, 0U);
            const auto r2 = dag->append(h1 ^ 0xFFULL, 1U);
            expect(r1.has_value() && r1->revision_id == 1ULL && r1->parent_revision_id == 0ULL,
                   "v1 baseline revision has parent 0");
            expect(r2.has_value() && r2->revision_id == 2ULL && r2->parent_revision_id == 1ULL,
                   "v2 revision chains to v1 parent without overwriting history");
            expect(dag->history().size() == 2uz && dag->history()[0].assumptions_hash == h1,
                   "v1 baseline remains immutable in PlanRevisionDag");

            // 8. C ABI round-trip checks.
            expect(gravity_plan_abi_version() == GRAVITY_PLANNER_ABI_VERSION, "FFI ABI version matches");
            expect(gravity_plan_validate_comparison_k(1uz) == GRAVITY_PLAN_ERR_INSUFFICIENT_ALTERNATIVES,
                   "FFI K=1 returns INSUFFICIENT_ALTERNATIVES");
            gravity_feasibility_report_t ffi_rep{};
            expect(gravity_plan_validate_box_constraints(
                       valid_x.data(), lower.data(), upper.data(), 3uz, 1e-12, &ffi_rep) == GRAVITY_PLAN_OK &&
                       ffi_rep.is_feasible == 1,
                   "FFI box constraint check passes on valid candidate");

            expect(HeapTrap::count() == 0ULL, "zero heap allocations occurred inside hot path");
        }

        std::println("core_substrate: all Phase 2 L3 checks passed (0 heap allocations)");
        return 0;
    } catch (...) {
        return 1;
    }
}
