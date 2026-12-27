cmake_minimum_required(VERSION 3.16)
project(qqwp_native VERSION 0.1.0 LANGUAGES C)

option(BUILD_SHARED_LIBS "Build qqwp_native as a shared library" ON)
option(QQWP_WITH_WEBP
    "Enable WebP exports and vectors using a system libwebp (never downloaded)" OFF)
option(QQWP_BUILD_SELFTEST "Build and register the upstream native selftest" ON)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

if(QQWP_WITH_WEBP)
    # The upstream PowerShell build downloads libwebp. This build deliberately
    # never does: desktop users opt in and provide development files locally.
    find_package(WebP QUIET)
    if(NOT TARGET WebP::webp)
        find_path(QQWP_WEBP_INCLUDE_DIR NAMES webp/decode.h)
        find_library(QQWP_WEBP_LIBRARY NAMES webp libwebp)
        if(QQWP_WEBP_INCLUDE_DIR AND QQWP_WEBP_LIBRARY)
            add_library(WebP::webp UNKNOWN IMPORTED)
            set_target_properties(WebP::webp PROPERTIES
                IMPORTED_LOCATION "${QQWP_WEBP_LIBRARY}"
                INTERFACE_INCLUDE_DIRECTORIES "${QQWP_WEBP_INCLUDE_DIR}")
        endif()
    endif()
    if(NOT TARGET WebP::webp)
        message(FATAL_ERROR
            "QQWP_WITH_WEBP=ON requires system libwebp development files. "
            "Install libwebp-dev (Debian/Ubuntu), webp-devel (Fedora), or the "
            "WebP SDK and set CMAKE_PREFIX_PATH. No source download will be attempted. "
            "Use -DQQWP_WITH_WEBP=OFF only when WebP is intentionally not required.")
    endif()
    # Animated WebP exports use libwebpdemux, a separate system library.
    if(NOT TARGET WebP::webpdemux)
        find_library(QQWP_WEBPDEMUX_LIBRARY NAMES webpdemux libwebpdemux)
        if(QQWP_WEBPDEMUX_LIBRARY)
            add_library(WebP::webpdemux UNKNOWN IMPORTED)
            set_target_properties(WebP::webpdemux PROPERTIES
                IMPORTED_LOCATION "${QQWP_WEBPDEMUX_LIBRARY}"
                INTERFACE_INCLUDE_DIRECTORIES "${QQWP_WEBP_INCLUDE_DIR}"
                INTERFACE_LINK_LIBRARIES WebP::webp)
        endif()
    endif()
    if(NOT TARGET WebP::webpdemux)
        message(FATAL_ERROR
            "QQWP_WITH_WEBP=ON also requires the system libwebpdemux library "
            "(normally included in libwebp-dev/webp-devel). No download will be attempted.")
    endif()
endif()
if(NOT QQWP_WITH_WEBP)
    message(STATUS "qqwp_native: WebP disabled; exports will return failure and selftest will report SKIP")
endif()

add_library(qqwp_native_objects OBJECT
    core/core.c
    core/selftest.c
    net/qq_codec.c
    net/qq_crypto.c
    net/qq_energy.c
    platform/material_cache.c
    platform/refresh_policy.c
    third_party/micro-ecc/uECC.c
    qqwp_exports.c
    abi.c)
# Vendored micro-ecc uses GNU inline assembly for its compiler barrier.
# Keep strict C11 for all other native sources.
if(CMAKE_C_COMPILER_ID MATCHES "^(GNU|Clang|AppleClang)$" AND NOT MSVC)
    set_source_files_properties(third_party/micro-ecc/uECC.c PROPERTIES COMPILE_OPTIONS "-std=gnu11")
endif()
# With no explicit type this follows BUILD_SHARED_LIBS.
add_library(qqwp_native)

target_include_directories(qqwp_native_objects PUBLIC
    $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}>
    $<INSTALL_INTERFACE:include/qqwp_native>)
target_include_directories(qqwp_native_objects PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}/core
    ${CMAKE_CURRENT_SOURCE_DIR}/net
    ${CMAKE_CURRENT_SOURCE_DIR}/platform
    ${CMAKE_CURRENT_SOURCE_DIR}/third_party/micro-ecc)

target_compile_definitions(qqwp_native_objects PRIVATE
    # Matches the include guard in platform-specific.inc: suppress micro-ecc's
    # ambient CryptGenRandom//dev/urandom fallback. ECDH injects its RNG.
    uECC_PLATFORM_SPECIFIC_H_
    uECC_PLATFORM=uECC_arch_other
    uECC_WORD_SIZE=4
    uECC_SUPPORTS_secp160r1=0
    uECC_SUPPORTS_secp192r1=0
    uECC_SUPPORTS_secp224r1=0
    uECC_SUPPORTS_secp256k1=0
    uECC_SUPPORT_COMPRESSED_POINT=0
    WEBP_DISABLE_STATS
    QQWP_WITH_WEBP=$<BOOL:${QQWP_WITH_WEBP}>)

if(QQWP_WITH_WEBP)
    target_link_libraries(qqwp_native_objects PUBLIC WebP::webp)
    target_link_libraries(qqwp_native_objects PUBLIC WebP::webpdemux)
endif()

if(MSVC)
    target_compile_options(qqwp_native_objects PRIVATE /W3 /wd4244 /wd4267 /wd4146)
    target_compile_definitions(qqwp_native_objects PRIVATE _CRT_SECURE_NO_WARNINGS)
else()
    target_compile_options(qqwp_native_objects PRIVATE -Wall -Wextra)
endif()

set_target_properties(qqwp_native_objects PROPERTIES
    C_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
target_link_libraries(qqwp_native PRIVATE qqwp_native_objects)
if(QQWP_WITH_WEBP)
    target_link_libraries(qqwp_native PRIVATE WebP::webp)
    target_link_libraries(qqwp_native PRIVATE WebP::webpdemux)
endif()

if(BUILD_SHARED_LIBS)
    target_compile_definitions(qqwp_native_objects PRIVATE QQWP_BUILD_DLL QQWP_SHARED)
    target_compile_definitions(qqwp_native PUBLIC QQWP_SHARED)
endif()
set_target_properties(qqwp_native PROPERTIES
    OUTPUT_NAME qqwp_native
    VERSION ${PROJECT_VERSION}
    SOVERSION 0)

if(QQWP_BUILD_SELFTEST)
    enable_testing()
    # Core/selftest.c is compiled into qqwp_native; invoke its exported wrapper
    # so this tests the actual library without requiring hidden h1qq_* exports.
    add_executable(qqwp_selftest selftest_main.c)
    target_include_directories(qqwp_selftest PRIVATE ${CMAKE_CURRENT_SOURCE_DIR})
    target_compile_definitions(qqwp_selftest PRIVATE
        QQWP_WITH_WEBP=$<BOOL:${QQWP_WITH_WEBP}>)
    if(BUILD_SHARED_LIBS)
        target_compile_definitions(qqwp_selftest PRIVATE QQWP_SHARED)
    endif()
    target_link_libraries(qqwp_selftest PRIVATE qqwp_native)
    if(MSVC)
        target_compile_options(qqwp_selftest PRIVATE /W3 /wd4244 /wd4267 /wd4146)
    endif()
    add_test(NAME qqwp_native.selftest COMMAND qqwp_selftest)
endif()

include(GNUInstallDirs)
install(TARGETS qqwp_native
    ARCHIVE DESTINATION ${CMAKE_INSTALL_LIBDIR}
    LIBRARY DESTINATION ${CMAKE_INSTALL_LIBDIR}
    RUNTIME DESTINATION ${CMAKE_INSTALL_BINDIR})
install(FILES qqwp_exports.h DESTINATION ${CMAKE_INSTALL_INCLUDEDIR}/qqwp_native)
