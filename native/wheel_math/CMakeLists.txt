cmake_minimum_required(VERSION 3.28)

project(wheel_math
    VERSION 0.1.0
    DESCRIPTION "C++23 Prediction Market Probability Models Math Engine with portable C ABI"
    LANGUAGES CXX
)

include(CTest)
include(GNUInstallDirs)

# Locate header-only Boost.Math (supporting Homebrew on macOS and standard Linux/Windows prefixes).
find_package(Boost REQUIRED CONFIG)

# Strict compiler warning profile applied privately to all project targets.
add_library(wheel_math_warnings INTERFACE)
target_compile_options(wheel_math_warnings INTERFACE
    $<$<CXX_COMPILER_ID:GNU,Clang,AppleClang>:
        -Wall
        -Wextra
        -Wpedantic
        -Wconversion
        -Wsign-conversion
        -Wshadow
        -Wnon-virtual-dtor
        -Wold-style-cast
        -Wcast-qual
        -Woverloaded-virtual
        -Wnull-dereference
        -Wformat=2
        -fno-fast-math
        -Werror
    >
    $<$<CXX_COMPILER_ID:MSVC>:
        /W4
        /WX
        /sdl
        /permissive-
        /Zc:__cplusplus
        /Zc:preprocessor
        /Zc:inline
        /EHsc
        /utf-8
        /DNOMINMAX
        /DWIN32_LEAN_AND_MEAN
    >
)

# Shared library target exposing the portable extern "C" ABI.
add_library(wheel_math SHARED
    src/abi.cpp
    src/coherence.cpp
    src/sports_ratings.cpp
    src/sports_scores.cpp
    src/elections.cpp
    src/macro.cpp
    src/assets.cpp
    src/weather_counts.cpp
    src/odds.cpp
)
add_library(wheel::math ALIAS wheel_math)

target_compile_features(wheel_math PUBLIC cxx_std_23)
set_target_properties(wheel_math PROPERTIES
    CXX_EXTENSIONS OFF
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN ON
    VERSION ${PROJECT_VERSION}
    SOVERSION ${PROJECT_VERSION_MAJOR}
)

target_compile_definitions(wheel_math
    PRIVATE
        WHEEL_MATH_EXPORTS
        WHEEL_MATH_VERSION_MAJOR=${PROJECT_VERSION_MAJOR}
        WHEEL_MATH_VERSION_MINOR=${PROJECT_VERSION_MINOR}
        WHEEL_MATH_VERSION_PATCH=${PROJECT_VERSION_PATCH}
)

target_include_directories(wheel_math
    PUBLIC
        $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
        $<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>
)

target_link_libraries(wheel_math
    PRIVATE
        wheel_math_warnings
        Boost::headers
)

if(BUILD_TESTING)
    add_executable(wheel_math_tests
        tests/test_abi.cpp
    )
    target_compile_features(wheel_math_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_abi_tests COMMAND wheel_math_tests)

    add_executable(wheel_math_coherence_tests
        tests/test_coherence.cpp
    )
    target_compile_features(wheel_math_coherence_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_coherence_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_coherence_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
            Boost::headers
    )
    add_test(NAME wheel_math_coherence_tests COMMAND wheel_math_coherence_tests)

    add_executable(wheel_math_sports_ratings_tests
        tests/test_sports_ratings.cpp
    )
    target_compile_features(wheel_math_sports_ratings_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_sports_ratings_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_sports_ratings_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_sports_ratings_tests COMMAND wheel_math_sports_ratings_tests)

    add_executable(wheel_math_sports_scores_tests
        tests/test_sports_scores.cpp
    )
    target_compile_features(wheel_math_sports_scores_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_sports_scores_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_sports_scores_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_sports_scores_tests COMMAND wheel_math_sports_scores_tests)

    add_executable(wheel_math_elections_tests
        tests/test_elections.cpp
    )
    target_compile_features(wheel_math_elections_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_elections_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_elections_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_elections_tests COMMAND wheel_math_elections_tests)

    add_executable(wheel_math_macro_tests
        tests/test_macro.cpp
    )
    target_compile_features(wheel_math_macro_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_macro_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_macro_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_macro_tests COMMAND wheel_math_macro_tests)

    add_executable(wheel_math_assets_tests
        tests/test_assets.cpp
    )
    target_compile_features(wheel_math_assets_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_assets_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_assets_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_assets_tests COMMAND wheel_math_assets_tests)

    add_executable(wheel_math_weather_counts_tests
        tests/test_weather_counts.cpp
    )
    target_compile_features(wheel_math_weather_counts_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_weather_counts_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_weather_counts_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_weather_counts_tests COMMAND wheel_math_weather_counts_tests)

    add_executable(wheel_math_hardening_tests
        tests/test_hardening_and_concurrency.cpp
    )
    target_compile_features(wheel_math_hardening_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_hardening_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_hardening_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_hardening_tests COMMAND wheel_math_hardening_tests)

    add_executable(wheel_math_odds_tests
        tests/test_odds.cpp
    )
    target_compile_features(wheel_math_odds_tests PRIVATE cxx_std_23)
    set_target_properties(wheel_math_odds_tests PROPERTIES CXX_EXTENSIONS OFF)
    target_link_libraries(wheel_math_odds_tests
        PRIVATE
            wheel::math
            wheel_math_warnings
    )
    add_test(NAME wheel_math_odds_tests COMMAND wheel_math_odds_tests)
endif()
