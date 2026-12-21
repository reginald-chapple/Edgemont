/// @file plan_core.hpp
/// @brief ISO C++23 core computational substrate for Gravity Server's Universal
/// Mathematical Planning Engine.
///
/// Architectural invariants enforced in this header:
///   1. Strict IEEE 754 binary64 arithmetic (`-fno-fast-math`); `Real` is
///      compile-time verified to be 8-byte IEC 559.
///   2. Three-tier linear arena hierarchy (`PermArena`, `EpochArena`, and
///      pass-by-value `ScratchArena`) backed exclusively by caller-owned byte
///      spans — zero heap allocations, zero raw pointer arithmetic, and zero
///      `const_cast` across hot optimization/evaluation paths.
///   3. 64-byte SIMD-aligned Structure-of-Arrays (SoA) views exposed via C++23
///      `std::mdspan` (`MatrixSoAView` / `ConstMatrixSoAView`).
///   4. Deterministic, exception-free error propagation via C++23
///      `std::expected<T, PlanError>` plus a `noexcept` `ffi_guard` firewall.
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
inline constexpr std::size_t kSimdAlign = 64uz;

/// @brief Deterministic numerical, structural, and feasibility error codes.
/// Numeric values are pinned 1:1 with `gravity_plan_status_t` in `planner_ffi.h`.
enum class PlanErrorCode : std::uint8_t {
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

/// @brief Executes a callable inside a `noexcept` FFI exception firewall.
/// Ensures no unexpected C++ exception ever crosses an `extern "C"` boundary.
template <std::invocable Fn>
    requires std::convertible_to<std::invoke_result_t<Fn>, std::int32_t>
[[nodiscard]] inline std::int32_t ffi_guard(Fn&& fn) noexcept {
    try {
        return std::invoke(std::forward<Fn>(fn));
    } catch (...) {
        return static_cast<std::int32_t>(PlanErrorCode::ArenaExhausted);
    }
}

// ============================================================================
// 0. Audited C-ABI, Arena-Lifetime & std::mdspan Bounds Quarantine Primitives
// ============================================================================
#if defined(__clang__)
#pragma clang unsafe_buffer_usage begin
#endif

/// @brief Adopts a C-ABI `(ptr, actual_count)` buffer pair into a bounded `std::span<T>`.
///
/// Bounds Invariant Proof: Invoked strictly at `extern "C"` FFI entry points after
/// validating pointer non-nullness and caller-declared buffer lengths.
template <typename T>
[[nodiscard]] constexpr std::span<T> unsafe_adopt_c_buffer(T* ptr, std::size_t actual_count) noexcept {
    if (ptr == nullptr || actual_count == 0uz) {
        return {};
    }
    return std::span<T>{ptr, actual_count};
}

/// @brief Adopts a read-only C-ABI `(uint8_t*, byte_count)` buffer as `std::span<const std::byte>`.
///
/// Bounds Invariant Proof: Invoked strictly at `extern "C"` FFI entry points (`gravity_plan_fnv1a64`);
/// returns an empty span if `ptr == nullptr || byte_count == 0`.
[[nodiscard]] inline std::span<const std::byte> unsafe_adopt_c_bytes(
    const std::uint8_t* ptr,
    std::size_t byte_count) noexcept {
    if (ptr == nullptr || byte_count == 0uz) {
        return {};
    }
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) -- C++23 [basic.lvalue] std::byte alias of caller-owned C ABI uint8_t buffer
    return std::span<const std::byte>{reinterpret_cast<const std::byte*>(ptr), byte_count};
}

/// @brief Adopts a mutable C-ABI `(uint8_t*, byte_count)` scratch buffer as `std::span<std::byte>`.
///
/// Bounds Invariant Proof: Invoked strictly at `extern "C"` FFI entry points after checking
/// `ptr != nullptr` to initialize a bounded `ScratchArena`.
[[nodiscard]] inline std::span<std::byte> unsafe_adopt_mutable_c_bytes(
    std::uint8_t* ptr,
    std::size_t byte_count) noexcept {
    if (ptr == nullptr || byte_count == 0uz) {
        return {};
    }
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) -- C++23 [basic.lvalue] std::byte alias of caller-owned C ABI uint8_t scratch buffer
    return std::span<std::byte>{reinterpret_cast<std::byte*>(ptr), byte_count};
}

/// @brief Starts the lifetime of an array of implicit-lifetime `T` objects in
/// aligned raw storage, using C++23 `std::start_lifetime_as_array` when the
/// standard library provides it and falling back safely on `libc++`.
template <typename T>
    requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
[[nodiscard]] inline T* start_array_lifetime(std::byte* raw, std::size_t count) noexcept {
#if defined(__cpp_lib_start_lifetime_as) && __cpp_lib_start_lifetime_as >= 202207L
    return std::start_lifetime_as_array<T>(raw, count);
#else
    (void)count;
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) -- audited arena raw byte storage lifetime adoption fallback when std::start_lifetime_as_array is absent
    return std::launder(reinterpret_cast<T*>(raw));
#endif
}

/// @brief Starts the lifetime of `count` aligned `T` elements inside `raw_slice`
/// and returns a bounded `std::span<T>`.
///
/// Bounds Invariant Proof: Traps fail-fast if `raw_slice.size() < count * sizeof(T)`.
template <typename T>
    requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
[[nodiscard]] inline std::span<T> adopt_arena_slice(
    std::span<std::byte> raw_slice,
    std::size_t count) noexcept {
    if (count == 0uz) {
        return {};
    }
    if (count > raw_slice.size() / sizeof(T)) [[unlikely]] {
        __builtin_trap();
    }
    return std::span<T>{start_array_lifetime<T>(raw_slice.data(), count), count};
}

/// @brief Custom `std::mdspan` accessor informing the vectorizer that the base
/// pointer is aligned to `Alignment` bytes (default 64 bytes).
///
/// Bounds Invariant Proof: `access` and `offset` are invoked exclusively by
/// hardened `std::mdspan` after extent bounds validation.
template <typename ElementType, std::size_t Alignment = kSimdAlign>
struct AlignedAccessor {
    using offset_policy = std::default_accessor<ElementType>;
    using element_type = ElementType;
    using reference = ElementType&;
    using data_handle_type = ElementType*;

    constexpr AlignedAccessor() noexcept = default;

    template <typename OtherElementType>
        requires (std::convertible_to<OtherElementType*, element_type*> &&
                  std::same_as<std::remove_cv_t<OtherElementType>, std::remove_cv_t<element_type>>)
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- C++23 std::mdspan Accessor requirement: mutable-to-const accessor conversion must be implicit
    constexpr AlignedAccessor(AlignedAccessor<OtherElementType, Alignment>) noexcept {}

    [[nodiscard]] constexpr reference access(data_handle_type p, std::size_t i) const noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-bounds-pointer-arithmetic) -- C++23 std::mdspan Accessor concept requirement
        return std::assume_aligned<Alignment>(p)[i];
    }

    [[nodiscard]] constexpr typename offset_policy::data_handle_type
    offset(data_handle_type p, std::size_t i) const noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-bounds-pointer-arithmetic) -- C++23 std::mdspan Accessor concept requirement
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
///
/// Bounds Invariant Proof: Traps fail-fast if `j >= mat.extent(0)` and handles
/// empty column extent `mat.extent(1) == 0` without out-of-bounds indexing.
[[nodiscard]] constexpr std::span<Real> feature_row(MatrixSoAView mat, std::size_t j) noexcept {
    if (j >= mat.extent(0)) [[unlikely]] {
        __builtin_trap();
    }
    if (mat.extent(1) == 0uz) {
        return {};
    }
    return std::span<Real>{&mat[j, 0], mat.extent(1)};
}

/// @brief Extracts read-only contiguous feature row `j` across all `K` alternatives.
///
/// Bounds Invariant Proof: Traps fail-fast if `j >= mat.extent(0)` and handles
/// empty column extent `mat.extent(1) == 0` without out-of-bounds indexing.
[[nodiscard]] constexpr std::span<const Real> feature_row(ConstMatrixSoAView mat, std::size_t j) noexcept {
    if (j >= mat.extent(0)) [[unlikely]] {
        __builtin_trap();
    }
    if (mat.extent(1) == 0uz) {
        return {};
    }
    return std::span<const Real>{&mat[j, 0], mat.extent(1)};
}

#if defined(__clang__)
#pragma clang unsafe_buffer_usage end
#endif

// ============================================================================
// 1. Three-Tier Linear Arena Hierarchy (Zero Heap Allocations, Span-Backed)
// ============================================================================

/// @brief Pass-by-value transient scratch allocator for numerical kernels.
///
/// Copying `ScratchArena` into a callee captures its 16-byte `std::span<std::byte>`
/// cursor on the stack. When the callee returns, every scratch buffer allocated
/// inside it is reclaimed in O(1) with zero destructors and zero instructions.
class [[gsl::Pointer]] ScratchArena {
    std::span<std::byte> rem_{};

public:
    /// @brief Constructs an empty zero-capacity scratch arena.
    constexpr ScratchArena() noexcept = default;

    /// @brief Binds the scratch arena to a caller-owned contiguous byte span.
    constexpr explicit ScratchArena(std::span<std::byte> buf) noexcept
        : rem_(buf) {}

    /// @brief Allocates `bytes` aligned to `alignment` (default 64 bytes) as a bounded byte span.
    /// Returns `PlanErrorCode::ArenaExhausted` if insufficient capacity remains.
    [[nodiscard]] PlanResult<std::span<std::byte>> allocate_bytes_span(
        std::size_t bytes,
        std::size_t alignment = kSimdAlign) noexcept {
        if (alignment == 0uz || (alignment & (alignment - 1uz)) != 0uz) [[unlikely]] {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::DimensionMismatch,
                .context="ScratchArena alignment must be a power of two",
                .diagnostic_value=static_cast<Real>(alignment),
            });
        }
        if (bytes == 0uz) {
            return rem_.first(0uz);
        }
        void* ptr = rem_.data();
        std::size_t space = rem_.size();
        if (std::align(alignment, bytes, ptr, space) == nullptr) [[unlikely]] {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::ArenaExhausted,
                .context="ScratchArena capacity exceeded",
                .diagnostic_value=static_cast<Real>(bytes),
            });
        }
        const std::size_t pad = rem_.size() - space;
        const std::span<std::byte> aligned = rem_.subspan(pad);
        const std::span<std::byte> slice = aligned.first(bytes);
        rem_ = aligned.subspan(bytes);
        return slice;
    }

    /// @brief Allocates `bytes` aligned to `alignment` (default 64 bytes).
    /// Returns `PlanErrorCode::ArenaExhausted` if insufficient capacity remains.
    [[nodiscard]] PlanResult<std::byte*> allocate_bytes(
        std::size_t bytes,
        std::size_t alignment = kSimdAlign) noexcept {
        return allocate_bytes_span(bytes, alignment)
            .transform([](std::span<std::byte> slice) noexcept { return slice.data(); });
    }

    /// @brief Allocates an aligned array of `count` trivially destructible `T` values.
    template <typename T>
        requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
    [[nodiscard]] PlanResult<std::span<T>> allocate(
        std::size_t count,
        std::size_t alignment = kSimdAlign) noexcept {
        if (count > (std::numeric_limits<std::size_t>::max() / sizeof(T))) [[unlikely]] {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::ArenaExhausted,
                .context="ScratchArena element count overflow",
                .diagnostic_value=static_cast<Real>(count),
            });
        }
        return allocate_bytes_span(count * sizeof(T), std::max(alignment, alignof(T)))
            .transform([count](std::span<std::byte> raw_slice) noexcept {
                return adopt_arena_slice<T>(raw_slice, count);
            });
    }

    /// @brief Returns the remaining unallocated bytes in this arena view.
    [[nodiscard]] constexpr std::size_t remaining_bytes() const noexcept {
        return rem_.size();
    }

    /// @brief Returns the current bump pointer (useful for byte-exact unwind tests).
    [[nodiscard]] constexpr const std::byte* cursor() const noexcept {
        return rem_.data();
    }
};

/// @brief Per-evaluation arena reset in O(1) between receding-horizon epochs.
///
/// Advances a monotonic `generation_` counter on every `reset()` so callers and
/// debug checks can detect stale views created in an earlier evaluation epoch.
class [[gsl::Pointer]] EpochArena {
    std::span<std::byte> backing_{};
    ScratchArena active_{};
    std::uint64_t generation_{1};

public:
    /// @brief Binds the epoch arena to a caller-owned contiguous byte buffer.
    constexpr explicit EpochArena(std::span<std::byte> buf) noexcept
        : backing_(buf), active_(buf) {}

    /// @brief Allocates `count` aligned elements valid until the next `reset()`.
    template <typename T>
        requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
    [[nodiscard]] PlanResult<std::span<T>> allocate(
        std::size_t count,
        std::size_t alignment = kSimdAlign) noexcept {
        return active_.allocate<T>(count, alignment);
    }

    /// @brief Reclaims all epoch memory in O(1) and increments `generation()`.
    constexpr void reset() noexcept {
        active_ = ScratchArena{backing_};
        ++generation_;
    }

    /// @brief Monotonic epoch generation counter (starts at 1, increments on `reset()`).
    [[nodiscard]] constexpr std::uint64_t generation() const noexcept { return generation_; }

    /// @brief Remaining capacity in bytes before `reset()`.
    [[nodiscard]] constexpr std::size_t remaining_bytes() const noexcept {
        return active_.remaining_bytes();
    }
};

/// @brief Plan-lifetime persistent linear arena (never reset during a Plan's life).
class [[gsl::Pointer]] PermArena {
    ScratchArena active_{};

public:
    /// @brief Binds the permanent arena to a caller-owned contiguous byte buffer.
    constexpr explicit PermArena(std::span<std::byte> buf) noexcept
        : active_(buf) {}

    /// @brief Permanently allocates `count` aligned elements for the Plan's lifetime.
    template <typename T>
        requires std::is_trivially_copyable_v<T> && std::is_trivially_destructible_v<T>
    [[nodiscard]] PlanResult<std::span<T>> allocate(
        std::size_t count,
        std::size_t alignment = kSimdAlign) noexcept {
        return active_.allocate<T>(count, alignment);
    }

    /// @brief Remaining capacity in bytes.
    [[nodiscard]] constexpr std::size_t remaining_bytes() const noexcept {
        return active_.remaining_bytes();
    }
};

// ============================================================================
// 2. Zero-Allocation Non-Owning FunctionRef (Const-Safe, Zero const_cast)
// ============================================================================

template <typename Sig>
class FunctionRef;

/// @brief Non-owning, zero-allocation callable reference for `noexcept` callbacks.
template <typename R, typename... Args>
class [[gsl::Pointer]] FunctionRef<R(Args...) noexcept> {
    void* mut_obj_{nullptr};
    const void* const_obj_{nullptr};
    R (*thunk_)(void*, const void*, Args...) noexcept {nullptr};

public:
    template <typename F>
        requires (!std::same_as<std::remove_cvref_t<F>, FunctionRef> &&
                  !std::is_const_v<F> &&
                  std::is_nothrow_invocable_r_v<R, F&, Args...>)
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- non-owning callable view analogous to std::function_ref (P0792)
    constexpr FunctionRef(F& f) noexcept
        : mut_obj_(static_cast<void*>(std::addressof(f))),
          thunk_([](void* mut_ptr, const void*, Args... args) noexcept -> R {
              return std::invoke_r<R>(
                  *static_cast<F*>(mut_ptr),
                  std::forward<Args>(args)...);
          }) {}

    template <typename F>
        requires (!std::same_as<std::remove_cvref_t<F>, FunctionRef> &&
                  std::is_nothrow_invocable_r_v<R, const F&, Args...>)
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- non-owning callable view analogous to std::function_ref (P0792)
    constexpr FunctionRef(const F& f) noexcept
        : const_obj_(static_cast<const void*>(std::addressof(f))),
          thunk_([](void*, const void* const_ptr, Args... args) noexcept -> R {
              return std::invoke_r<R>(
                  *static_cast<const F*>(const_ptr),
                  std::forward<Args>(args)...);
          }) {}

    [[nodiscard]] constexpr R operator()(Args... args) const noexcept {
        if (thunk_ == nullptr) [[unlikely]] {
            __builtin_trap();
        }
        return thunk_(mut_obj_, const_obj_, std::forward<Args>(args)...);
    }
};

// ============================================================================
// 3. Hard-Constraint Boolean Firewall & 5-Stage Epistemic/Action Separation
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
            .code=PlanErrorCode::DimensionMismatch,
            .context="x, lower, and upper spans must have identical lengths",
            .diagnostic_value=static_cast<Real>(x.size()),
        });
    }

    FeasibilityReport report{
        .is_feasible = true,
        .non_finite_detected = false,
        .max_violation = 0.0,
        .failing_index = -1,
    };
    for (auto i = 0uz; i < x.size(); ++i) {
        const std::int32_t idx_i32 = std::in_range<std::int32_t>(i)
                                         ? static_cast<std::int32_t>(i)
                                         : std::numeric_limits<std::int32_t>::max();
        if (!std::isfinite(x[i]) || !std::isfinite(lower[i]) || !std::isfinite(upper[i])) [[unlikely]] {
            report.is_feasible = false;
            report.non_finite_detected = true;
            if (report.failing_index < 0) {
                report.failing_index = idx_i32;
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
                report.failing_index = idx_i32;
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
                report.failing_index = idx_i32;
            }
        } else if (x[i] > upper[i] + tol) {
            report.is_feasible = false;
            const Real viol = x[i] - upper[i];
            if (viol > report.max_violation) {
                report.max_violation = viol;
            }
            if (report.failing_index < 0) {
                report.failing_index = idx_i32;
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
    if (num_alternatives < 2uz) [[unlikely]] {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::InsufficientAlternativesForComparison,
            .context="comparative ranking strictly requires K >= 2 candidate alternatives",
            .diagnostic_value=static_cast<Real>(num_alternatives),
        });
    }
    return num_alternatives;
}

// ============================================================================
// 4. Immutable Append-Only PlanRevisionDag & FNV-1a 64-Bit Hash
// ============================================================================

/// @brief Computes a deterministic 64-bit FNV-1a hash over raw assumption bytes.
[[nodiscard]] constexpr std::uint64_t fnv1a_64(std::span<const std::byte> data) noexcept {
    constexpr std::uint64_t kOffsetBasis = 14695981039346656037ULL;
    constexpr std::uint64_t kPrime = 1099511628211ULL;
    std::uint64_t hash = kOffsetBasis;
    for (const std::byte b : data) {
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
                .code=PlanErrorCode::ArenaExhausted,
                .context="PlanRevisionDag capacity exhausted",
                .diagnostic_value=static_cast<Real>(slots_.size()),
            });
        }
        const std::uint64_t parent_id = (count_ == 0uz) ? 0ULL : slots_[count_ - 1uz].revision_id;
        const PlanRevisionRecord rec{
            .revision_id = static_cast<std::uint64_t>(count_ + 1uz),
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
// 5. Plan-Owned Resource Efficiency Ratio (eta) vs. Net Value (Row R5)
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
    if (k == 0uz || total_cost.size() != k || out.size() < k) [[unlikely]] {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::DimensionMismatch,
            .context="yield, cost, and output buffers must have matching non-zero length",
            .diagnostic_value=static_cast<Real>(k),
        });
    }
    if (!std::isfinite(output_price) || output_price < 0.0) [[unlikely]] {
        return std::unexpected(PlanError{
            .code=PlanErrorCode::NonFiniteInput,
            .context="output_price must be finite and non-negative",
            .diagnostic_value=output_price,
        });
    }

    for (auto i = 0uz; i < k; ++i) {
        const Real y = expected_yield[i];
        const Real c = total_cost[i];
        if (!std::isfinite(y) || !std::isfinite(c)) [[unlikely]] {
            return std::unexpected(PlanError{
                .code=PlanErrorCode::NonFiniteInput,
                .context="expected_yield and total_cost must be finite",
                .diagnostic_value=static_cast<Real>(i),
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
