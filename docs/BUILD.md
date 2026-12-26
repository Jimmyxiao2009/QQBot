# Build

## Policy

Builds run in GitHub Actions, not in the maintained phone workspace. Do not install SDKs, restore packages or invoke CMake/dotnet locally unless the user explicitly changes this constraint.

## Prerequisites in CI

- .NET SDK 10.0 (LTS).
- CMake 3.24+ and a C compiler for the runner architecture.
- Avalonia 12.2.2 packages restored from NuGet.
- Optional system WebP for image preview; core Headless must not require desktop/WebP components.

## Targets

| Runtime | Desktop | Headless | Native |
| --- | --- | --- | --- |
| win-x64 | ZIP | ZIP | DLL |
| win-arm64 | ZIP | ZIP | DLL |
| linux-x64 | tar.gz | tar.gz | SO |
| linux-arm64 | tar.gz | tar.gz | SO |
| osx-x64 | ZIP | ZIP | DYLIB |
| osx-arm64 | APP/ZIP | ZIP | DYLIB |

The CI design and actual runner limitations are documented in `CI-DELIVERY-DESIGN.md`. Native libraries are built for the target RID before publishing. Self-contained artifacts include the .NET runtime. No artifact is signed in this repository.

## Verification sequence

1. Restore with locked dependency versions and deterministic settings.
2. Build native selftest and run the preserved vectors.
3. Build the solution with warnings as errors.
4. Run unit and integration tests; upload test result artifacts even on failure.
5. Run formatting, dependency and secret scans.
6. Publish Desktop and Headless separately for each supported RID.
7. Smoke-test the Headless executable on its target OS; GUI launch requires a runner desktop session and is recorded separately.

See the workflow files for the authoritative commands. A successful managed build does not prove native ABI, real QQ behavior or framework compatibility.
