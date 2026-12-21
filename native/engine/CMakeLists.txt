cmake_minimum_required(VERSION 3.28)

project(gravity_planner
    VERSION 0.2.0
    DESCRIPTION "Gravity Server ISO C++23 Universal Mathematical Planning Engine"
    LANGUAGES CXX
)

# -----------------------------------------------------------------------------
# Target-centric warning & IEEE 754 determinism bundle (zero directory mutation)
# -----------------------------------------------------------------------------
add_library(gravity_planner_warnings INTERFACE)
target_compile_features(gravity_planner_warnings INTERFACE cxx_std_23)

if (MSVC)
    target_compile_options(gravity_planner_warnings INTERFACE
        /W4 /WX /sdl /permissive- /Zc:__cplusplus /Zc:preprocessor /Zc:inline
        /EHsc /utf-8 /fp:precise /DNOMINMAX /DWIN32_LEAN_AND_MEAN
    )
else()
    target_compile_options(gravity_planner_warnings INTERFACE
        -Wall -Wextra -Wpedantic
        -Wconversion -Wsign-conversion -Wshadow
        -Wnon-virtual-dtor -Wold-style-cast -Wcast-qual
        -Woverloaded-virtual -Wnull-dereference -Wformat=2
        -Werror
        -fno-fast-math -ffp-contract=fast
    )
endif()

option(GRAVITY_ENABLE_SANITIZERS "Enable AddressSanitizer and UndefinedBehaviorSanitizer" OFF)
if (GRAVITY_ENABLE_SANITIZERS AND NOT MSVC)
    target_compile_options(gravity_planner_warnings INTERFACE
        -O1 -g -fno-omit-frame-pointer -fsanitize=address,undefined
    )
    target_link_options(gravity_planner_warnings INTERFACE
        -fsanitize=address,undefined
    )
endif()

# -----------------------------------------------------------------------------
# Core static library linked by CTest suites
# -----------------------------------------------------------------------------
set(GRAVITY_PLANNER_SOURCES
    src/core/planner_ffi.cpp
    src/scheduling/scheduling.cpp
    src/resource/resource.cpp
    src/resource/optimization.cpp
    src/risk/risk_mpc.cpp
    src/risk/cvar_milp.cpp
)

add_library(gravity_planner STATIC ${GRAVITY_PLANNER_SOURCES})
add_library(gravity::planner ALIAS gravity_planner)

set_target_properties(gravity_planner PROPERTIES
    CXX_STANDARD 23
    CXX_STANDARD_REQUIRED ON
    CXX_EXTENSIONS OFF
    POSITION_INDEPENDENT_CODE ON
)

target_include_directories(gravity_planner
    PUBLIC
        $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
        $<INSTALL_INTERFACE:include>
)

target_link_libraries(gravity_planner
    PRIVATE
        gravity_planner_warnings
)

# -----------------------------------------------------------------------------
# Cross-platform shared library for .NET [LibraryImport] P/Invoke (planner_ffi.h)
# Produces libgravity_planner.dylib (macOS), libgravity_planner.so (Linux),
# or gravity_planner.dll (Windows) with default-hidden symbol visibility.
# -----------------------------------------------------------------------------
add_library(gravity_planner_shared SHARED ${GRAVITY_PLANNER_SOURCES})
add_library(gravity::planner_shared ALIAS gravity_planner_shared)

set_target_properties(gravity_planner_shared PROPERTIES
    OUTPUT_NAME gravity_planner
    CXX_STANDARD 23
    CXX_STANDARD_REQUIRED ON
    CXX_EXTENSIONS OFF
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN ON
    POSITION_INDEPENDENT_CODE ON
)

target_compile_definitions(gravity_planner_shared
    PUBLIC
        GRAVITY_PLANNER_SHARED
    PRIVATE
        GRAVITY_PLANNER_EXPORTS
)

target_include_directories(gravity_planner_shared
    PUBLIC
        $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
        $<INSTALL_INTERFACE:include>
)

target_link_libraries(gravity_planner_shared
    PRIVATE
        gravity_planner_warnings
)

# -----------------------------------------------------------------------------
# L3 C++23 Verification Suite (consumes L2 golden fixtures from ../proofs/fixtures)
# -----------------------------------------------------------------------------
include(CTest)
if (BUILD_TESTING)
    add_executable(test_core_substrate
        tests/test_core_substrate.cpp
    )
    set_target_properties(test_core_substrate PROPERTIES
        CXX_STANDARD 23
        CXX_STANDARD_REQUIRED ON
        CXX_EXTENSIONS OFF
    )
    target_link_libraries(test_core_substrate
        PRIVATE
            gravity::planner
            gravity_planner_warnings
    )
    target_compile_definitions(test_core_substrate
        PRIVATE
            GRAVITY_PROOFS_FIXTURES_DIR="${CMAKE_CURRENT_SOURCE_DIR}/../proofs/fixtures"
    )
    add_test(NAME core_substrate COMMAND test_core_substrate)

    add_executable(test_scheduling
        tests/test_scheduling.cpp
    )
    set_target_properties(test_scheduling PROPERTIES
        CXX_STANDARD 23
        CXX_STANDARD_REQUIRED ON
        CXX_EXTENSIONS OFF
    )
    target_link_libraries(test_scheduling
        PRIVATE
            gravity::planner
            gravity_planner_warnings
    )
    target_compile_definitions(test_scheduling
        PRIVATE
            GRAVITY_PROOFS_FIXTURES_DIR="${CMAKE_CURRENT_SOURCE_DIR}/../proofs/fixtures"
    )
    add_test(NAME scheduling COMMAND test_scheduling)

    add_executable(test_resource
        tests/test_resource.cpp
    )
    set_target_properties(test_resource PROPERTIES
        CXX_STANDARD 23
        CXX_STANDARD_REQUIRED ON
        CXX_EXTENSIONS OFF
    )
    target_link_libraries(test_resource
        PRIVATE
            gravity::planner
            gravity_planner_warnings
    )
    target_compile_definitions(test_resource
        PRIVATE
            GRAVITY_PROOFS_FIXTURES_DIR="${CMAKE_CURRENT_SOURCE_DIR}/../proofs/fixtures"
    )
    add_test(NAME resource COMMAND test_resource)

    add_executable(test_risk_mpc
        tests/test_risk_mpc.cpp
    )
    set_target_properties(test_risk_mpc PROPERTIES
        CXX_STANDARD 23
        CXX_STANDARD_REQUIRED ON
        CXX_EXTENSIONS OFF
    )
    target_link_libraries(test_risk_mpc
        PRIVATE
            gravity::planner
            gravity_planner_warnings
    )
    target_compile_definitions(test_risk_mpc
        PRIVATE
            GRAVITY_PROOFS_FIXTURES_DIR="${CMAKE_CURRENT_SOURCE_DIR}/../proofs/fixtures"
    )
    add_test(NAME risk_mpc COMMAND test_risk_mpc)

    add_executable(test_cvar_milp
        tests/test_cvar_milp.cpp
    )
    set_target_properties(test_cvar_milp PROPERTIES
        CXX_STANDARD 23
        CXX_STANDARD_REQUIRED ON
        CXX_EXTENSIONS OFF
    )
    target_link_libraries(test_cvar_milp
        PRIVATE
            gravity::planner
            gravity_planner_warnings
    )
    add_test(NAME cvar_milp COMMAND test_cvar_milp)
endif()
