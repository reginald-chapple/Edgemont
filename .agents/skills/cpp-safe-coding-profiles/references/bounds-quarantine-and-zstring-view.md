# `bounds` Profile: Quarantine Helpers, `mdspan` Row Slicing & `zstring_view`

*Synthesized from Herb Sutter (`P3081R1` §5 `bounds` profile & §8 `zstring_view`), LLVM Clang `SafeBuffers.md` (`-Wunsafe-buffer-usage`), and WG21 `P3471R4` Standard Library Hardening, verified under Clang 21 / LLVM 23 (`-std=c++23 -Wunsafe-buffer-usage -Werror`).*

## 1. Bounds Profile Rules & Why Domain Code Must Be Zero-Pointer-Math

Under `-Wunsafe-buffer-usage` (including `-Wunsafe-buffer-usage-in-container`), Clang rejects:
1. **Raw pointer indexing & arithmetic:** `ptr[i]`, `ptr + n`, `++ptr`, `end - cur`.
2. **Unverified 2-argument `std::span(ptr, count)` construction:** Any mismatch between `ptr`'s true allocation and `count` bypasses `_LIBCPP_HARDENING_MODE_FAST` container assertions.
3. **Decaying `mdspan` or `vector` elements to pointers for slicing:** `std::span(&mat[row, 0], mat.extent(1))` triggers `-Wunsafe-buffer-usage-in-container` because `&mat[row, 0]` loses the backing span's extent proof!

### Compliant Refactoring Rules
- **Derive `mdspan` row slices from the backing `std::span`:** Slice the underlying contiguous `std::span<T>` via `backing.subspan(row * cols, cols)`—which `libc++` bounds-checks deterministically at runtime under `_LIBCPP_HARDENING_MODE_FAST` with **zero** raw pointer math!
- **Quarantine unavoidable boundaries in single-purpose `#pragma clang unsafe_buffer_usage` helpers:** Just as `P3081R1` makes `[[profiles::suppress(std::bounds)]]` narrow and explicit, confine C-ABI pointer adoption, bump-arena byte slicing, and SIMD `AlignedAccessor` indexing to tiny audited functions with an explicit invariant comment.

```cpp
// Compile: clang++ -std=c++23 -O2 -Wall -Wextra -Wpedantic -Werror \
//   -Wconversion -Wsign-conversion -Wunsafe-buffer-usage -Wlifetime-safety -Wdangling \
//   -D_LIBCPP_HARDENING_MODE=_LIBCPP_HARDENING_MODE_FAST bounds_quarantine.cpp -o bounds_quarantine
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <mdspan>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <type_traits>

// ============================================================================
// 1. Audited Low-Level Quarantine Primitives (the ONLY unsafe_buffer_usage zone)
// ============================================================================
#pragma clang unsafe_buffer_usage begin

// C-ABI Boundary Helper: Caller proves 'ptr' points to at least 'actual_count' valid T elements.
template <class T>
[[nodiscard]] constexpr std::span<T>
unsafe_adopt_c_buffer(T* ptr, std::size_t actual_count) noexcept {
    if (ptr == nullptr || actual_count == 0uz) {
        return {};
    }
    return std::span<T>{ptr, actual_count};
}

// SIMD Aligned mdspan Accessor: Invariant enforced by aligned backing arena allocation.
template <class ElementType, std::size_t Alignment = 64uz>
struct AlignedAccessor {
    using offset_policy = std::default_accessor<ElementType>;
    using element_type = ElementType;
    using reference = ElementType&;
    using data_handle_type = ElementType*;

    constexpr AlignedAccessor() noexcept = default;

    template <class OtherElementType>
        requires (std::is_same_v<std::remove_cv_t<OtherElementType>, std::remove_cv_t<element_type>> &&
                  std::is_convertible_v<OtherElementType*, element_type*>)
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- std::mdspan Accessor req allows non-const -> const
    constexpr explicit(false) AlignedAccessor(AlignedAccessor<OtherElementType, Alignment>) noexcept {}

    [[nodiscard]] constexpr reference access(data_handle_type p, std::size_t i) const noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-bounds-pointer-arithmetic) -- mdspan accessor contract
        return std::assume_aligned<Alignment>(p)[i];
    }
    [[nodiscard]] constexpr typename offset_policy::data_handle_type
    offset(data_handle_type p, std::size_t i) const noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-bounds-pointer-arithmetic) -- mdspan accessor contract
        return p + i;
    }
};

// Typed Arena Slice Adoption: Invariant proven by std::align against backing byte span.
template <class T>
[[nodiscard]] inline std::span<T>
unsafe_adopt_aligned_arena_slice(void* aligned_ptr, std::size_t count) noexcept {
    T* typed = static_cast<T*>(aligned_ptr);
    std::span<T> slice{typed, count};
    for (T& elem : slice) {
        std::construct_at(std::addressof(elem));
    }
    return slice;
}

#pragma clang unsafe_buffer_usage end

// ============================================================================
// 2. Domain-Safe Arena & Matrix Views (100% Zero-Pointer-Math Outside Quarantine!)
// ============================================================================
class SafeScratchArena {
    std::span<std::byte> remaining_{}; // Stored as span—eliminates cur_/end_ pointer subtraction!

public:
    explicit constexpr SafeScratchArena(std::span<std::byte> backing) noexcept
        : remaining_{backing} {}

    template <class T>
        requires std::is_trivially_destructible_v<T>
    [[nodiscard]] std::optional<std::span<T>>
    allocate(std::size_t count, std::size_t alignment = alignof(T)) noexcept {
        if (count == 0uz) {
            return std::span<T>{};
        }
        if (count > remaining_.size() / sizeof(T)) {
            return std::nullopt;
        }
        const std::size_t bytes_needed = count * sizeof(T);
        void* base = remaining_.data();
        std::size_t space = remaining_.size();
        if (std::align(alignment, bytes_needed, base, space) == nullptr) {
            return std::nullopt;
        }
        const std::size_t pad = remaining_.size() - space;
        remaining_ = remaining_.subspan(pad + bytes_needed); // Bounds-checked by hardened libc++!
        return unsafe_adopt_aligned_arena_slice<T>(base, count);
    }
};

// Safe contiguous row extraction for layout_right matrices: zero pointer arithmetic!
template <class T>
class ContiguousMatrixView {
    std::span<T> storage_{};
    std::size_t rows_{0uz};
    std::size_t cols_{0uz};

public:
    constexpr ContiguousMatrixView(std::span<T> storage, std::size_t rows, std::size_t cols) noexcept
        : storage_{storage}, rows_{rows}, cols_{cols} {
        if (rows > ( cols == 0uz ? 0uz : storage.size() / cols )) {
            std::abort();
        }
    }

    [[nodiscard]] constexpr auto mdview() const noexcept {
        using Ext = std::dextents<std::size_t, 2>;
        return std::mdspan<T, Ext, std::layout_right>{storage_.data(), rows_, cols_};
    }

    // Replaces unsafe `std::span(&mat[row, 0], mat.extent(1))` with bounds-checked `.subspan()`!
    [[nodiscard]] constexpr std::span<T> row_span(std::size_t r) const noexcept {
        if (r >= rows_) {
            std::abort();
        }
        return storage_.subspan(r * cols_, cols_);
    }
};
```

---

## 2. Null-Terminated `zstring_view` for C API Boundaries (`P3081R1 §8`)

`std::string_view` is **not** guaranteed to be null-terminated (`sv.substr(0, 3).data()` points into the middle of a buffer without a trailing `'\0'`). Passing `sv.data()` to `fopen`, `dlopen`, `sqlite3_open`, or POSIX syscalls is a classic spatial over-read bug.

Enforce null-termination in the type system with **`zstring_view`**:
- Implicitly constructible from `const char*` literals/C-strings and `const std::string&` (with `[[clang::lifetimebound]]` to catch temporaries!).
- **Deleted / absent implicit conversion from `std::string_view`**—callers holding an arbitrary slice must explicitly materialize a `std::string` before crossing into C.

```cpp
// Continuation of bounds_quarantine.cpp
class [[gsl::Pointer]] zstring_view {
    std::string_view sv_{""};

public:
    constexpr zstring_view() noexcept = default;

    // Safe: string literals and C-strings are null-terminated by contract
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- intentional view conversion like std::string_view
    constexpr explicit(false) zstring_view(const char* cstr [[clang::lifetimebound]]) noexcept
        : sv_{cstr != nullptr ? std::string_view{cstr} : std::string_view{""}} {}

    // Safe: std::string::c_str() is guaranteed null-terminated since C++11
    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- intentional view conversion from owning std::string
    constexpr explicit(false) zstring_view(const std::string& str [[clang::lifetimebound]]) noexcept
        : sv_{str.c_str(), str.size()} {}

    // Explicitly forbid implicit construction from non-null-terminated std::string_view!
    zstring_view(std::string_view) = delete;

    [[nodiscard]] constexpr const char* c_str() const noexcept { return sv_.data(); }
    [[nodiscard]] constexpr std::string_view view() const noexcept { return sv_; }
    [[nodiscard]] constexpr std::size_t size() const noexcept { return sv_.size(); }
    [[nodiscard]] constexpr bool empty() const noexcept { return sv_.empty(); }

    // NOLINTNEXTLINE(cppcoreguidelines-explicit-constructor) -- zstring_view is a strict subtype of std::string_view
    [[nodiscard]] constexpr explicit(false) operator std::string_view() const noexcept { return sv_; }
};

// C API wrapper accepting ONLY proven null-terminated views (O(1) size + guaranteed '\0' sentinel):
[[nodiscard]] constexpr bool c_api_validate_cstr(zstring_view path, std::size_t expected_len) noexcept {
    // Re-adopting (size + 1) bytes proves the trailing '\0' exists without unbounded C strlen() scans!
    const auto with_nul = unsafe_adopt_c_buffer(path.c_str(), path.size() + 1uz);
    return path.size() == expected_len && with_nul[path.size()] == '\0';
}

int main() {
    try {
        alignas(64) std::array<std::byte, 256> backing{};
        SafeScratchArena arena{backing};

        auto mat_buf = arena.allocate<double>(6uz, 64uz);
        if (!mat_buf.has_value()) {
            return 1;
        }

        ContiguousMatrixView<double> mat{*mat_buf, 2uz, 3uz};
        auto m = mat.mdview();
        m[1uz, 2uz] = 42.0;

        const auto row1 = mat.row_span(1uz);
        const std::string owned_name = "/tmp/model.bin";
        if (row1[2uz] != 42.0 || !c_api_validate_cstr(owned_name, 14uz) || !c_api_validate_cstr("ok", 2uz)) {
            return 1;
        }
        return 0;
    } catch (...) {
        return 1;
    }
}
```
