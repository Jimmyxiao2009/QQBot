# QQBot.Native build and loading contract

The C algorithms and vectors are copied unchanged from the pinned QQWP
`efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`. Portability edits are limited to
export annotations, system-WebP include names, optional-WebP stubs that return
failure, ABI introspection and an explicit WebP-skip message in the selftest.
The selftest dispatches through the exported `qqwp_core_selftest` wrapper so it
exercises the built library without exposing internal `h1qq_*` symbols.
No algorithm or vector is rewritten. micro-ecc is retained in-tree.

## CMake targets

- `qqwp_native`: static or shared library, controlled by `BUILD_SHARED_LIBS`
  (default `ON`). Output name is `qqwp_native` (`.dll`, `.so` or `.dylib`).
  All of `core`, `net`, `platform`, the export wrappers, micro-ecc and ABI probe
  are included.
- `qqwp_selftest`: runs the complete original core suite, wrapper checks, ECDH,
  signer and, when enabled, the original WebP vector. Registered as
  `qqwp_native.selftest` with CTest.

`QQWP_WITH_WEBP` defaults to `OFF` so headless builds never download
dependencies. With `ON`, CMake only looks for installed libwebp and the separate
libwebpdemux library (needed by animated WebP) and fails configuration if either
is absent. It never invokes the upstream download script.
The ABI feature bit then tells managed callers that WebP is available; disabled
exports return `0`, not a false successful decode.

The native platform files have no file-system or RTC calls. Their inputs are
explicit (epoch seconds, UUID bytes, entropy, body bytes). See
`platform/platform_contract.h`. Managed signer persistence uses
`IDeviceMaterialStore`; wall-clock access uses `TimeProvider`. No UWP APIs are
used.

## CI commands (do not run a local build on the development phone)

Headless, shared library plus all non-WebP original vectors:

```sh
cmake -S src/QQBot.Native -B artifacts/native/linux-x64 \
  -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DQQWP_WITH_WEBP=OFF
cmake --build artifacts/native/linux-x64 --parallel
ctest --test-dir artifacts/native/linux-x64 --output-on-failure
```

Desktop WebP-enabled build (Ubuntu runner, `sudo apt-get install libwebp-dev`):

```sh
cmake -S src/QQBot.Native -B artifacts/native/webp \
  -DCMAKE_BUILD_TYPE=Release -DQQWP_WITH_WEBP=ON
cmake --build artifacts/native/webp --parallel
ctest --test-dir artifacts/native/webp --output-on-failure
```

Static-library check (objects are reused by the normal static build):

```sh
cmake -S src/QQBot.Native -B artifacts/native/static \
  -DBUILD_SHARED_LIBS=OFF -DQQWP_WITH_WEBP=OFF
cmake --build artifacts/native/static --parallel
ctest --test-dir artifacts/native/static --output-on-failure
```

Windows (Developer PowerShell, x64 Native Tools command prompt):

```powershell
cmake -S src/QQBot.Native -B artifacts/native/win-x64 -A x64 -DQQWP_WITH_WEBP=OFF
cmake --build artifacts/native/win-x64 --config Release --parallel
ctest -C Release --test-dir artifacts/native/win-x64 --output-on-failure
```

macOS (arm64 or x64 runner):

```sh
cmake -S src/QQBot.Native -B artifacts/native/macos \
  -DCMAKE_OSX_ARCHITECTURES="arm64;x64" -DQQWP_WITH_WEBP=OFF
cmake --build artifacts/native/macos --parallel
ctest --test-dir artifacts/native/macos --output-on-failure
```

Place the artifact beside the managed application or under
`runtimes/<rid>/native/` (for example `runtimes/linux-x64/native/libqqwp_native.so`).
`QQWP_NATIVE_LIBRARY` may point to an exact path. The resolver probes
`qqwp_native`, `libqqwp_native.so`, `libqqwp_native.dylib` and Windows names,
including RID subdirectories. Missing libraries throw
`NativeUnavailableException`; no managed algorithm fallback exists.
An existing but unloadable, stale, or ABI-incompatible artifact throws
`NativeArtifactInvalidException` and is never treated as an optional skip.

## ABI

All entry points are `extern "C"`, `cdecl`, and exported with
`__declspec(dllexport)` on Windows or default visibility on GCC/Clang. Internal
symbols are hidden for shared builds. Protocol bytes are loaded/stored
byte-wise, never through host-endian pointer casts. ABI version 1 supports
little-endian hosts, rejects a changed 160-byte material cache or 88-byte cached
result layout, and exposes `qqwp_get_abi_info`. `qqwp_core_selftest` exposes all
original core result counters to managed tests.

`qqwp_ecdh` retains the upstream process-global RNG state. The managed facade
serializes both `Ecdh` and `TryEcdh`; external native callers must provide the
same serialization. The other native exports use caller-owned or stack state.

Run managed tests on each runner after publishing the native artifact:

```sh
dotnet test tests/QQBot.Native.Tests/QQBot.Native.Tests.csproj -c Release
# CI must require native execution instead of an explicit skip:
QQWP_REQUIRE_NATIVE=1 dotnet test tests/QQBot.Native.Tests/QQBot.Native.Tests.csproj -c Release
# WebP-enabled runner:
QQWP_REQUIRE_NATIVE=1 QQWP_REQUIRE_WEBP=1 dotnet test tests/QQBot.Native.Tests/QQBot.Native.Tests.csproj -c Release
```

Native integration tests use an xUnit v2 discovery-time `NativeFactAttribute`.
They are reported as skipped with a concrete reason when the library is absent,
unless `QQWP_REQUIRE_NATIVE=1`, which leaves the test enabled so its explicit
availability check fails. `NativeWebPFactAttribute` applies the same policy to
the optional feature with `QQWP_REQUIRE_WEBP=1`. No dynamic-skip API or false
passing fallback is used.
