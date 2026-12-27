# Acceptance ledger

Updated: 2026-12-27. Status: **Alpha CI validation passed; real QQ login remains unverified**. Counts and links below come from actual GitHub Actions artifacts and local execution of a downloaded ARM64 package. They are not inferred from source declarations.

## Final build evidence

- Published Alpha prerelease: [v0.1.0-alpha.1](https://github.com/Jimmyxiao2009/QQBot/releases/tag/v0.1.0-alpha.1), **34 uploaded assets**, public and marked prerelease. The release build reran all six platform jobs successfully from the tagged commit before publication.
- CI run: [52063857056](https://github.com/Jimmyxiao2009/QQBot/actions/runs/52063857056), commit `58d3362532b591b4a7a8d75a8bd5a38ffa7d5b32`.
- Release build: [52065339707](https://github.com/Jimmyxiao2009/QQBot/actions/runs/52065339707), tag commit `1400bd6bd512ca2b30ae3b985fec94e33ed660b8`. All six build jobs passed. The final publish-metadata command initially failed because `gh release view --jq` also required `--json`; the complete draft and assets were verified, then the draft was published manually. The workflow command is corrected on `main`.
- Six platform jobs: Windows x64/ARM64, Linux x64/ARM64, macOS x64/ARM64. Each job built the native library with CMake, ran CTest, built the full .NET solution, ran all xUnit projects against the real native ABI, published self-contained Headless and Desktop, packaged both, and ran the packaged Headless `version`, `doctor`, and `config validate` smoke commands.
- Linux x64 and Linux ARM64 additionally built and ran the chiseled Docker image with a read-only root filesystem, `/tmp` tmpfs, all capabilities dropped, no-new-privileges, and the configured non-root UID; both packaged Headless user-space smoke tests passed.
- Source-quality job passed structured-file checks, shell syntax checks, `dotnet format --verify-no-changes`, dependency vulnerability audit, and gitleaks.
- Native CTest reports **1/1 test executable passed** on each platform. That executable runs the native vector suite; the packaged doctor reports **491 core checks passed** on the locally executed Linux ARM64 artifact.

## Execution ledger

| Item | Status | Evidence / blocker |
| --- | --- | --- |
| Structured XML/JSON/YAML and solution project-reference checks | Passed | `python3 scripts/check-source.py`; static only |
| Non-vendored `git diff --check` | Passed | Third-party micro-ecc whitespace preserved verbatim |
| Packaging shell syntax and macOS bundle layout | Passed | `bash -n scripts/package.sh`; synthetic Linux Headless and macOS `.app` packaging checks; no recursive bundle |
| Native 491-path source inventory | Passed | 491 current-source paths match 491 upstream paths |
| Native CTest on six platforms | Passed | CI run above; 1/1 executable per platform |
| Full solution xUnit tests on Linux x64 | Passed | 792 discovered, **791 passed, 0 failed, 1 intentionally not executed** (`WebPVectorPassesWhenFeatureWasBuilt`; WebP is disabled) |
| Full solution xUnit tests on other five platforms | Passed | Each matrix job completed its real-native xUnit step successfully |
| Windows x64/ARM64 Headless and Desktop packages | Passed | Packaged `version`, `doctor`, and `config validate`; unsigned |
| Linux x64/ARM64 Headless and Desktop packages | Passed | Packaged smoke, user-space supervision, and Docker doctor |
| macOS x64/ARM64 Headless and `.app` packages | Passed | Build/package/Headless smoke; **GUI was not launched on macOS hardware** |
| Dependency vulnerability audit and gitleaks | Passed | Source-quality job in CI run above |
| Downloaded Linux ARM64 package checksum | Passed | `sha256sum -c qqbot-headless-linux-arm64.tar.gz.sha256` |
| Published Linux ARM64 release asset checksum | Passed | Downloaded through the GitHub asset API; per-file SHA-256 and `SHA256SUMS` entry both matched `6b8f55bd1c59b1c94f89732da81242a83c479de68f73cba57b7285181e61df01` |
| Downloaded Linux ARM64 `qqbot version` | Passed | Returned `0.1.0.0`, `OneBot 11`, management protocol version 1 |
| Downloaded Linux ARM64 `qqbot doctor --json` | Passed | `status=ok`, `storageWritable=true`, native `available=true`, `selfCheckPassed=true`, `coreChecks=491`, `onlineVerified=false` |
| Downloaded Linux ARM64 no-account user-space lifecycle | Passed | Real packaged binary started, wrote management token/storage, reported status, and stopped gracefully; no QQ account configured |
| Supervisor synthetic lifecycle suite | Passed | Concurrent start, PID ownership/PID reuse, slow stop, crash recovery, log rotation, and graceful stop |
| Linux x64 binary execution on this phone | Blocked | Host is ARM64; downloaded x64 apphost returns `Exec format error`; no x64 emulator is installed. Linux x64 execution evidence is the GitHub Ubuntu 26.04 job, not this phone. |
| Real QQ scan/login/message send-receive | Not Verified | Requires a user-authorized test account and human scan; no QR or session was generated |
| Third-party framework against a live QQ account | Not Verified | Requires real login first |
| Direct user Altare Sandbox validation | Not Verified | No Sandbox access was provided; validation used GitHub Ubuntu 26.04 and local ARM64 no-root execution |
| Code signing / Windows notarization | Blocked | No signing credentials or authorization |

## Test count policy

Passed/failed/skipped counts are read from the actual Linux x64 TRX artifacts. Theory rows are counted as their executed cases. The one native `NotExecuted` case is intentional because WebP is compiled off; it is not counted as passed. Other platform jobs are reported as successful full-solution runs rather than assigning unverified per-project counts.

| Project | Discovered | Passed | Failed | Not executed |
| --- | ---: | ---: | ---: | ---: |
| CLI | 34 | 34 | 0 | 0 |
| Core | 69 | 69 | 0 | 0 |
| Host | 69 | 69 | 0 | 0 |
| Integration | 19 | 19 | 0 | 0 |
| Native | 16 | 15 | 0 | 1 |
| OneBot | 456 | 456 | 0 | 0 |
| Protocol | 55 | 55 | 0 | 0 |
| SDK | 31 | 31 | 0 | 0 |
| Transport | 43 | 43 | 0 | 0 |
| **Total** | **792** | **791** | **0** | **1** |

## Delivered scope and remaining limits

- Nine production modules and nine test projects; .NET 10 solution; six-RID GitHub Actions matrix.
- OneBot API catalog with 38 public actions; unsupported actions return explicit failures.
- Self-contained Headless/Desktop packages, Linux Docker image archives, per-package SHA-256 files, and a release `SHA256SUMS`/`BUILD-INFO` asset.
- Altare no-root/no-systemd/no-Docker deployment is documented in [DEPLOYMENT.md](DEPLOYMENT.md); Linux `linux-keyfile` must be explicitly enabled in configuration.
- `linux-keyfile` uses AES-GCM but stores its key beside the ciphertext; it is not a TPM or OS keyring.
- Real QQ authentication, QR display, ticket restoration, message delivery, media transfer, long-term online behavior, and cross-network login remain unverified. `doctor` deliberately reports `onlineVerified=false`.
- macOS `.app` packaging is verified, but GUI startup is not hardware-tested. Windows/macOS artifacts are unsigned and unnotarized.
