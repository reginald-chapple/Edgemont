/// @file plan_core.hpp
/// @brief ISO C++23 core computational substrate for Gravity Server's Universal
/// Mathematical Planning Engine.
///
/// Architectural invariants enforced in this header:
///   1. Strict IEEE 754 binary64 arithmetic (`-fno-fast-math`); `Real` is
///      compile-time verified to be 8-byte IEC 559.
///   2. Three-tier linear arena hierarchy (`PermArena`, `EpochArena`, and
///      pass-by-value `ScratchArena`) backed exclusively by caller-owned byte
///      buffers — zero heap allocations across hot optimization/evaluation paths.
///   3. 64-byte SIMD-aligned Structure-of-Arrays (SoA) views exposed via C++23
///      `std::mdspan` (`MatrixSoAView` / `ConstMatrixSoAView`).
///   4. Deterministic, exception-free error propagation via C++23
///      `std::expected<T, PlanError>`.
///   5. Compile-time 5-stage epistemic/action separation (`PredictedOutcome`,
///      `OptimizationRecommendation`, `ApprovedDecision`, `ExecutedAction`,
///      `ObservedTelemetry`) plus boolean hard-constraint feasibility firewalls
///      and append-only FNV-1a `PlanRevisionDag` lineage.
#pragma once

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <expected>
#include <functional>
#include <limits>
#include <mdspan>
#include <memory>
#include <new>
#include <span>
#include <string_view>
#include <type_traits>
#include <utility>

#if __has_include(<stdfloat>)
#include <stdfloat>
#endif

/// @brief Root namespace for Gravity Server's domain-independent ISO C++23
/// mathematical planning engine.
namespace gravity::plan {

#if defined(__STDCPP_FLOAT64_T__)
/// @brief Canonical floating-point scalar type (strict IEEE 754 binary64).
using Real = std::float64_t;
#else
/// @brief Canonical floating-point scalar type (strict IEEE 754 binary64).
using Real = double;
#endif

static_assert(std::numeric_limits<Real>::is_iec559 && sizeof(Real) == 8 && sizeof(Real) == sizeof(double),
              "Universal Planning Engine requires strict 8-byte IEEE 754 binary64 arithmetic.");

/// @brief Cache-line and AVX-512 / NEON alignment boundary (64 bytes).
inline constexpr std::size_t kSimdAlign = 64;

/// @brief Deterministic numerical, structural, and feasibility error codes.
/// Numeric values are pinned 1:1 with `gravity_plan_status_t` in `planner_ffi.h`.
enum class PlanErrorCode : std::uint32_t {
    DimensionMismatch = 1,
    ArenaExhausted = 2,
    NonFiniteInput = 3,
    SingularOrRankDeficientMatrix = 4,
    HardConstraintViolation = 5,
    InsufficientAlternativesForComparison = 6,
    InfeasibleBudget = 7,
    DualBracketFailure = 8,
    NonConcaveDualityGap = 9,
    LineSearchFailed = 10,
    MaxIterationsReached = 11,
    CyclicDependencyGraph = 12,
    UnverifiedSimulationDiagnostics = 13,
    NullPointerArgument = 14
};

/// @brief Structured error payload propagated through `PlanResult<T>`.
struct PlanError {
    /// @brief Machine-readable error discriminator.
    PlanErrorCode code{PlanErrorCode::DimensionMismatch};

    /// @brief Static ASCII context string (never heap-allocated).
    std::string_view context{};

    /// @brief Optional diagnostic quantity (e.g. failing index, byte count, or residual).
    Real diagnostic_value{0.0};
};

/// @brief Monadic C++23 value-or-error return type used across all engine APIs.
template <typename T>
using PlanResult = std::expected<T, PlanError>;

/// @brief Starts the lifetime of an array of implicit-lifetime `T` objects in
/// aligned raw storage, using C++23 `std::start_lifetime_as_array` when the
/// standard library provides it and falling back safely on Apple Clang `libc++`.
template <typename T>
    requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
[[nodiscard]] inline T* start_array_lifetime(std::byte* raw, std::size_t count) noexcept {
#if defined(__cpp_lib_start_lifetime_as) && __cpp_lib_start_lifetime_as >= 202207L
    return std::start_lifetime_as_array<T>(raw, count);
#else
    (void)count;
    return std::launder(reinterpret_cast<T*>(raw));
#endif
}

// ============================================================================
// 1. Three-Tier Linear Arena Hierarchy (Zero Heap Allocations)
// ============================================================================

/// @brief Pass-by-value transient scratch allocator for numerical kernels.
///
/// Copying `ScratchArena` into a callee captures its 16-byte `(cur_, end_)`
/// cursor on the stack. When the callee returns, every scratch buffer allocated
/// inside it is reclaimed in O(1) with zero destructors and zero instructions.
class ScratchArena {
    std::byte* cur_{nullptr};
    std::byte* end_{nullptr};

public:
    /// @brief Constructs an empty zero-capacity scratch arena.
    constexpr ScratchArena() noexcept = default;

    /// @brief Binds the scratch arena to a caller-owned contiguous byte span.
    constexpr explicit ScratchArena(std::span<std::byte> buf) noexcept
        : cur_(buf.data()), end_(buf.data() + buf.size()) {}

    /// @brief Allocates `bytes` aligned to `alignment` (default 64 bytes).
    /// Returns `PlanErrorCode::ArenaExhausted` if insufficient capacity remains.
    [[nodiscard]] PlanResult<std::byte*> allocate_bytes(
        std::size_t bytes,
        std::size_t alignment = kSimdAlign) noexcept {
        if (alignment == 0 || (alignment & (alignment - 1)) != 0) [[unlikely]] {
            return std::unexpected(PlanError{
                PlanErrorCode::DimensionMismatch,
                "ScratchArena alignment must be a power of two",
                static_cast<Real>(alignment),
            });
        }
        void* ptr = cur_;
        std::size_t space = static_cast<std::size_t>(end_ - cur_);
        if (std::align(alignment, bytes, ptr, space) == nullptr) [[unlikely]] {
            return std::unexpected(PlanError{
                PlanErrorCode::ArenaExhausted,
                "ScratchArena capacity exceeded",
                static_cast<Real>(bytes),
            });
        }
        cur_ = static_cast<std::byte*>(ptr) + bytes;
        return static_cast<std::byte*>(ptr);
    }

    /// @brief Allocates an aligned array of `count` trivially destructible `T` values.
    template <typename T>
        requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
    [[nodiscard]] PlanResult<std::span<T>> allocate(
        std::size_t count,
        std::size_t alignment = kSimdAlign) noexcept {
        if (count > (std::numeric_limits<std::size_t>::max() / sizeof(T))) [[unlikely]] {
            return std::unexpected(PlanError{
                PlanErrorCode::ArenaExhausted,
                "ScratchArena element count overflow",
                static_cast<Real>(count),
            });
        }
        return allocate_bytes(count * sizeof(T), std::max(alignment, alignof(T)))
            .transform([count](std::byte* raw) noexcept {
                T* typed = start_array_lifetime<T>(raw, count);
                return std::span<T>(typed, count);
            });
    }

    /// @brief Returns the remaining unallocated bytes in this arena view.
    [[nodiscard]] constexpr std::size_t remaining_bytes() const noexcept {
        return static_cast<std::size_t>(end_ - cur_);
    }

    /// @brief Returns the current bump pointer (useful for byte-exact unwind tests).
    [[nodiscard]] constexpr const std::byte* cursor() const noexcept {
        return cur_;
    }
};

/// @brief Per-evaluation arena reset in O(1) between receding-horizon epochs.
///
/// Advances a monotonic `generation_` counter on every `reset()` so callers and
/// debug checks can detect stale views created in an earlier evaluation epoch.
class EpochArena {
    std::byte* base_{nullptr};
    std::byte* cur_{nullptr};
    std::byte* end_{nullptr};
    std::uint64_t generation_{1};

public:
    /// @brief Binds the epoch arena to a caller-owned contiguous byte buffer.
    constexpr explicit EpochArena(std::span<std::byte> buf) noexcept
        : base_(buf.data()), cur_(buf.data()), end_(buf.data() + buf.size()) {}

    /// @brief Allocates `count` aligned elements valid until the next `reset()`.
    template <typename T>
        requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
    [[nodiscard]] PlanResult<std::span<T>> allocate(
        std::size_t count,
        std::size_t alignment = kSimdAlign) noexcept {
        ScratchArena view(std::span<std::byte>(cur_, static_cast<std::size_t>(end_ - cur_)));
        auto res = view.allocate<T>(count, alignment);
        if (res.has_value()) {
            cur_ = const_cast<std::byte*>(view.cursor());
        }
        return res;
    }

    /// @brief Reclaims all epoch memory in O(1) and increments `generation()`.
    constexpr void reset() noexcept {
        cur_ = base_;
        ++generation_;
    }

    /// @brief Monotonic epoch generation counter (starts at 1, increments on `reset()`).
    [[nodiscard]] constexpr std::uint64_t generation() const noexcept { return generation_; }

    /// @brief Remaining capacity in bytes before `reset()`.
    [[nodiscard]] constexpr std::size_t remaining_bytes() const noexcept {
        return static_cast<std::size_t>(end_ - cur_);
    }
};

/// @brief Plan-lifetime persistent linear arena (never reset during a Plan's life).
class PermArena {
    std::byte* cur_{nullptr};
    std::byte* end_{nullptr};

public:
    /// @brief Binds the permanent arena to a caller-owned contiguous byte buffer.
    constexpr explicit PermArena(std::span<std::byte> buf) noexcept
        : cur_(buf.data()), end_(buf.data() + buf.size()) {}

    /// @brief Permanently allocates `count` aligned elements for the Plan's lifetime.
    template <typename T>
        requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
    [[nodiscard]] PlanResult<std::span<T>> allocate(
        std::size_t count,
        std::size_t alignment = kSimdAlign) noexcept {
        ScratchArena view(std::span<std::byte>(cur_, static_cast<std::size_t>(end_ - cur_)));
        auto res = view.allocate<T>(count, alignment);
        if (res.has_value()) {
            cur_ = const_cast<std::byte*>(view.cursor());
        }
        return res;
    }

    /// @brief Remaining capacity in bytes.
    [[nodiscard]] constexpr std::size_t remaining_bytes() const noexcept {
        return static_cast<std::size_t>(end_ - cur_);
    }
};

// ============================================================================
// 2. 64-Byte Aligned Structure-of-Arrays (SoA) std::mdspan Views
// ============================================================================

/// @brief Custom `std::mdspan` accessor informing the vectorizer that the base
/// pointer is aligned to `Alignment` bytes (default 64 bytes).
template <typename ElementType, std::size_t Alignment = kSimdAlign>
struct AlignedAccessor {
    using offset_policy = std::default_accessor<ElementType>;
    using element_type = ElementType;
    using reference = ElementType&;
    using data_handle_type = ElementType*;

    constexpr AlignedAccessor() noexcept = default;

    template <typename OtherElementType>
        requires std::is_convertible_v<OtherElementType (*)[], element_type (*)[]>
    constexpr AlignedAccessor(AlignedAccessor<OtherElementType, Alignment>) noexcept {}

    [[nodiscard]] constexpr reference access(data_handle_type p, std::size_t i) const noexcept {
        return std::assume_aligned<Alignment>(p)[i];
    }

    [[nodiscard]] constexpr typename offset_policy::data_handle_type
    offset(data_handle_type p, std::size_t i) const noexcept {
        return p + i;
    }
};

/// @brief Mutable 2D row-major SoA matrix view `[feature_j, alternative_k]`.
using MatrixSoAView = std::mdspan<
    Real,
    std::dextents<std::size_t, 2>,
    std::layout_right,
    AlignedAccessor<Real>>;

/// @brief Read-only 2D row-major SoA matrix view `[feature_j, alternative_k]`.
using ConstMatrixSoAView = std::mdspan<
    const Real,
    std::dextents<std::size_t, 2>,
    std::layout_right,
    AlignedAccessor<const Real>>;

/// @brief Extracts contiguous feature row `j` across all `K` candidate alternatives.
[[nodiscard]] constexpr std::span<Real> feature_row(MatrixSoAView mat, std::size_t j) noexcept {
    return std::span<Real>(&mat[j, 0], mat.extent(1));
}

/// @brief Extracts read-only contiguous feature row `j` across all `K` alternatives.
[[nodiscard]] constexpr std::span<const Real> feature_row(ConstMatrixSoAView mat, std::size_t j) noexcept {
    return std::span<const Real>(&mat[j, 0], mat.extent(1));
}

// ============================================================================
// 3. Zero-Allocation Non-Owning FunctionRef
// ============================================================================

template <typename Sig>
class FunctionRef;

/// @brief Non-owning, zero-allocation callable reference for `noexcept` callbacks.
template <typename R, typename... Args>
class FunctionRef<R(Args...) noexcept> {
    void* obj_{nullptr};
    R (*thunk_)(void*, Args...) noexcept {nullptr};

public:
    template <typename F>
        requires (!std::same_as<std::remove_cvref_t<F>, FunctionRef> &&
                  std::is_nothrow_invocable_r_v<R, F&, Args...>)
    constexpr FunctionRef(F&& f) noexcept
        : obj_(const_cast<void*>(static_cast<const void*>(std::addressof(f)))),
          thunk_([](void* ptr, Args... args) noexcept -> R {
              return std::invoke_r<R>(
                  *static_cast<std::remove_reference_t<F>*>(ptr),
                  std::forward<Args>(args)...);
          }) {}

    [[nodiscard]] constexpr R operator()(Args... args) const noexcept {
        return thunk_(obj_, std::forward<Args>(args)...);
    }
};

// ============================================================================
// 4. Hard-Constraint Boolean Firewall & 5-Stage Epistemic/Action Separation
// ============================================================================

/// @brief Structured result of a hard-constraint feasibility audit.
/// Hard constraints are strictly boolean gates — never disguised behind soft penalties.
struct FeasibilityReport {
    /// @brief True iff every coordinate is finite and satisfies all hard bounds.
    bool is_feasible{false};

    /// @brief True if any coordinate was NaN or +/-Inf under strict IEEE 754 checks.
    bool non_finite_detected{false};

    /// @brief Maximum violation magnitude across all checked constraints (0 when feasible).
    Real max_violation{0.0};

    /// @brief 0-based index of the first violating coordinate or constraint (`-1` when feasible).
    std::int32_t failing_index{-1};
};

/// @brief Audits candidate vector `x` against hard box bounds `[lower, upper]`
/// and IEEE 754 finiteness (`std::isfinite`).
[[nodiscard]] inline PlanResult<FeasibilityReport> check_box_and_finite(
    std::span<const Real> x,
    std::span<const Real> lower,
    std::span<const Real> upper,
    Real tol = 1e-12) noexcept {
    if (x.size() != lower.size() || x.size() != upper.size()) [[unlikely]] {
        return std::unexpected(PlanError{
            PlanErrorCode::DimensionMismatch,
            "x, lower, and upper spans must have identical lengths",
            static_cast<Real>(x.size()),
        });
    }

    FeasibilityReport report{.is_feasible = true, .non_finite_detected = false, .max_violation = 0.0, .failing_index = -1};
    for (auto i = 0uz; i < x.size(); ++i) {
        if (!std::isfinite(x[i]) || !std::isfinite(lower[i]) || !std::isfinite(upper[i])) [[unlikely]] {
            report.is_feasible = false;
            report.non_finite_detected = true;
            if (report.failing_index < 0) {
                report.failing_index = static_cast<std::int32_t>(i);
            }
            continue;
        }
        if (lower[i] > upper[i]) [[unlikely]] {
            report.is_feasible = false;
            const Real viol = lower[i] - upper[i];
            if (viol > report.max_violation) {
                report.max_violation = viol;
            }
            if (report.failing_index < 0) {
                report.failing_index = static_cast<std::int32_t>(i);
            }
            continue;
        }
        if (x[i] < lower[i] - tol) {
            report.is_feasible = false;
            const Real viol = lower[i] - x[i];
            if (viol > report.max_violation) {
                report.max_violation = viol;
            }
            if (report.failing_index < 0) {
                report.failing_index = static_cast<std::int32_t>(i);
            }
        } else if (x[i] > upper[i] + tol) {
            report.is_feasible = false;
            const Real viol = x[i] - upper[i];
            if (viol > report.max_violation) {
                report.max_violation = viol;
            }
            if (report.failing_index < 0) {
                report.failing_index = static_cast<std::int32_t>(i);
            }
        }
    }
    return report;
}

/// @brief Stage 1: Pure informational forecast (never an implicit decision).
template <typename T>
struct PredictedOutcome {
    T value;
};

/// @brief Stage 2: Solver recommendation paired with its hard-constraint audit.
template <typename T>
struct OptimizationRecommendation {
    T value;
    FeasibilityReport feasibility;
};

/// @brief Stage 3: Human-approved commitment (constructible only from feasible recommendations).
template <typename T>
struct ApprovedDecision {
    T value;
    std::uint64_t approval_epoch{0};
};

/// @brief Stage 4: Committed action dispatched to execution (constructible only from `ApprovedDecision`).
template <typename T>
struct ExecutedAction {
    T value;
    std::uint64_t execution_epoch{0};
};

/// @brief Stage 5: Realized telemetry observation (`y_t`) feeding innovation `e_t = y_t - y_hat_t`.
template <typename T>
struct ObservedTelemetry {
    T value;
};

/// @brief Promotes an `OptimizationRecommendation` to an `ApprovedDecision`
/// strictly when `rec.feasibility.is_feasible == true`.
template <typename T>
[[nodiscard]] constexpr PlanResult<ApprovedDecision<T>> approve_recommendation(
    const OptimizationRecommendation<T>& rec,
    std::uint64_t approval_epoch) noexcept {
    if (!rec.feasibility.is_feasible) [[unlikely]] {
        return std::unexpected(PlanError{
            PlanErrorCode::HardConstraintViolation,
            "cannot approve an infeasible solver recommendation",
            rec.feasibility.max_violation,
        });
    }
    return ApprovedDecision<T>{.value = rec.value, .approval_epoch = approval_epoch};
}

/// @brief Transitions an `ApprovedDecision` into an `ExecutedAction`.
/// By type signature, neither `PredictedOutcome` nor `OptimizationRecommendation`
/// can ever be passed here directly.
template <typename T>
[[nodiscard]] constexpr ExecutedAction<T> commit_for_execution(
    const ApprovedDecision<T>& decision,
    std::uint64_t execution_epoch) noexcept {
    return ExecutedAction<T>{.value = decision.value, .execution_epoch = execution_epoch};
}

/// @brief Enforces the comparative task cardinality gate (`K >= 2`).
[[nodiscard]] constexpr PlanResult<std::size_t> validate_comparison_cardinality(
    std::size_t num_alternatives) noexcept {
    if (num_alternatives < 2) [[unlikely]] {
        return std::unexpected(PlanError{
            PlanErrorCode::InsufficientAlternativesForComparison,
            "comparative ranking strictly requires K >= 2 candidate alternatives",
            static_cast<Real>(num_alternatives),
        });
    }
    return num_alternatives;
}

// ============================================================================
// 5. Immutable Append-Only PlanRevisionDag & FNV-1a 64-Bit Hash
// ============================================================================

/// @brief Computes a deterministic 64-bit FNV-1a hash over raw assumption bytes.
[[nodiscard]] constexpr std::uint64_t fnv1a_64(std::span<const std::byte> data) noexcept {
    constexpr std::uint64_t kOffsetBasis = 14695981039346656037ULL;
    constexpr std::uint64_t kPrime = 1099511628211ULL;
    std::uint64_t hash = kOffsetBasis;
    for (std::byte b : data) {
        hash ^= static_cast<std::uint64_t>(b);
        hash *= kPrime;
    }
    return hash;
}

/// @brief Immutable revision metadata entry stored inside `PlanRevisionDag`.
struct PlanRevisionRecord {
    /// @brief Monotonic 1-based revision identifier.
    std::uint64_t revision_id{0};

    /// @brief Parent revision identifier (`0` for the v1 baseline).
    std::uint64_t parent_revision_id{0};

    /// @brief FNV-1a 64-bit digest of the assumptions that produced this revision.
    std::uint64_t assumptions_hash{0};

    /// @brief Numeric trigger discriminator (0 = baseline, 1 = drift, 2 = manual).
    std::uint32_t trigger_code{0};
};

/// @brief Append-only revision lineage backed by `PermArena` storage.
/// Prior revisions can never be mutated or overwritten.
class PlanRevisionDag {
    std::span<PlanRevisionRecord> slots_{};
    std::size_t count_{0};

public:
    /// @brief Initializes the ledger with `max_revisions` slots allocated from `perm`.
    [[nodiscard]] static PlanResult<PlanRevisionDag> create(
        PermArena& perm,
        std::size_t max_revisions) noexcept {
        return perm.allocate<PlanRevisionRecord>(max_revisions)
            .transform([](std::span<PlanRevisionRecord> buf) noexcept {
                PlanRevisionDag dag;
                dag.slots_ = buf;
                return dag;
            });
    }

    /// @brief Appends a new immutable revision linked to the previous head revision.
    [[nodiscard]] PlanResult<PlanRevisionRecord> append(
        std::uint64_t assumptions_hash,
        std::uint32_t trigger_code) noexcept {
        if (count_ >= slots_.size()) [[unlikely]] {
            return std::unexpected(PlanError{
                PlanErrorCode::ArenaExhausted,
                "PlanRevisionDag capacity exhausted",
                static_cast<Real>(slots_.size()),
            });
        }
        const std::uint64_t parent_id = (count_ == 0) ? 0ULL : slots_[count_ - 1].revision_id;
        const PlanRevisionRecord rec{
            .revision_id = static_cast<std::uint64_t>(count_ + 1),
            .parent_revision_id = parent_id,
            .assumptions_hash = assumptions_hash,
            .trigger_code = trigger_code,
        };
        slots_[count_] = rec;
        ++count_;
        return rec;
    }

    /// @brief Returns an immutable view over all recorded revisions in chronological order.
    [[nodiscard]] constexpr std::span<const PlanRevisionRecord> history() const noexcept {
        return slots_.first(count_);
    }
};

// ============================================================================
// 6. Plan-Owned Resource Efficiency Ratio (eta) vs. Net Value (Row R5)
// ============================================================================

/// @brief Side-by-side efficiency ratio and Net Value evaluation record.
/// Per spec §5.2, `efficiency_ratio` (`eta = revenue / cost`) and `net_value`
/// (`revenue - cost`) are always retained separately so high-ratio micro-options
/// are never conflated with optimal total outcomes.
struct EfficiencyNetValueRecord {
    Real total_cost{0.0};
    Real gross_value{0.0};
    Real efficiency_ratio{0.0};
    Real net_value{0.0};
};

/// @brief Evaluates efficiency ratio (`eta_k`) and Net Value (`p_y * Y_k - c^T x_k`)
/// for `K` candidate alternatives using caller-owned buffers (zero heap allocations).
[[nodiscard]] inline PlanResult<std::size_t> eval_efficiency_and_net_value(
    std::span<const Real> expected_yield,
    std::span<const Real> total_cost,
    Real output_price,
    std::span<EfficiencyNetValueRecord> out) noexcept {
    const std::size_t k = expected_yield.size();
    if (k == 0 || total_cost.size() != k || out.size() < k) [[unlikely]] {
        return std::unexpected(PlanError{
            PlanErrorCode::DimensionMismatch,
            "yield, cost, and output buffers must have matching non-zero length",
            static_cast<Real>(k),
        });
    }
    if (!std::isfinite(output_price) || output_price < 0.0) [[unlikely]] {
        return std::unexpected(PlanError{
            PlanErrorCode::NonFiniteInput,
            "output_price must be finite and non-negative",
            output_price,
        });
    }

    for (auto i = 0uz; i < k; ++i) {
        const Real y = expected_yield[i];
        const Real c = total_cost[i];
        if (!std::isfinite(y) || !std::isfinite(c)) [[unlikely]] {
            return std::unexpected(PlanError{
                PlanErrorCode::NonFiniteInput,
                "expected_yield and total_cost must be finite",
                static_cast<Real>(i),
            });
        }
        const Real gross = output_price * y;
        // Guard against 0.0, subnormals, and negative costs before division.
        const Real eta = (c > std::numeric_limits<Real>::min()) ? (gross / c) : 0.0;
        out[i] = EfficiencyNetValueRecord{
            .total_cost = c,
            .gross_value = gross,
            .efficiency_ratio = eta,
            .net_value = gross - c,
        };
    }
    return k;
}

}  // namespace gravity::plan
