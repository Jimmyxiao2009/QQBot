# QQBot handoff

Updated: 2026-12-27. Status: six-platform CI validation passed and [v0.1.0-alpha.1](https://github.com/Jimmyxiao2009/QQBot/releases/tag/v0.1.0-alpha.1) is published as a public prerelease with 34 assets. Real QQ login remains unverified. This file is the continuity entry point for the next agent.

## Non-negotiable constraints

1. No local builds, NuGet restores or SDK installation in this phone workspace. GitHub Actions owns compilation and tests.
2. The user has explicitly authorized public push and Alpha release publication. Real QQ login still requires an authorized account and human scan; never claim it passed without evidence.
3. Do not modify the QQWP upstream repository. Preserve its UWP/WM compatibility.
4. Never claim a feature is verified without evidence. Record Passed/Failed/Skipped/Blocked/Not Verified in `ACCEPTANCE.md`.
5. Secrets, QR codes, session files and private message data never enter Git.

## Repository state

- Independent Git repository at `/root/workspace/QQBot`, branch `main`.
- Public remote `origin` is `https://github.com/Jimmyxiao2009/QQBot.git`; branch `main` and release publication are authorized by the user. Agent commits use repository-only identity `QQBot Development Agent <qqbot-agent@localhost>`.
- `upstream/master` retains the reviewed QQWP commit `efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`.
- `.upstream/` contains read-only review clones and is ignored by Git.
- Native C sources are vendored without algorithm translation; licenses preserved.
- Root target is `net10.0`; Avalonia 12.2.2; Microsoft.Data.Sqlite 11.0.1. These versions passed the six-platform CI build and test matrix.

## Ownership

| Area | Owner/task | Contract |
| --- | --- | --- |
| Upstream/protocol audit | `protocol-audit` / `audit` | Read-only; produce audit docs |
| Native audit/build | `native-audit`, `native-impl` / `native` | `src/QQBot.Native`, native tests |
| Core/state/storage | `core-impl`, `messageid-impl` / `protocol`, `messageid` | Core; Storage subdirectory coordinated |
| Protocol port | `protocol-port` / `protocol` | Wire, Messaging, Sync |
| Protocol services | `protocol-network`, `protocol-service` / `protocol` | Login, SSO, media, lifecycle and real IQQProtocol facade |
| CLI/SDK | `cli-impl`, `sdk-impl` / `host`, `testing` | Real Host composition and independent clients |
| Connections | `connection-host` / `transport`, `host` | Unified HTTP/WS/reverse/POST targets |
| Host regression tests | `host-tests` / `testing` | Security, IPC, supervisor and configuration tests |
| OneBot | `onebot-impl` / `onebot` | OneBot project and tests |
| Transport | `transport-impl` / `transport` | Transport project and tests |
| Host | `host-impl` / `host` | Host project |
| Desktop | `desktop-impl` / `desktop` | Desktop project |
| Integration/CI/review | `lead` / `testing`, `release` | Solution, workflows, deployment, final docs |

## Contracts

- `docs/ARCHITECTURE-CONTRACT.md`: identity, delivery, failures, concurrency.
- `docs/MANAGEMENT-CONTRACT.md`: authenticated framed JSON-lines IPC.
- Runtime composition: CLI registers `QqProtocol` and `UnifiedOneBotConnection`; each account has its own signer/device store. Supervisor is the only `protocol.Events` consumer and synchronously publishes to the account projector.
- OneBot message IDs are positive SQLite Int64 as a documented backward-compatible extension; unsupported APIs and unknown send outcomes fail explicitly (`1400` / project code `1502`).
- Actual source interfaces supersede initial design suggestions. Update contracts when integration changes them.

## Resume checklist

1. Read `git status`, recent commits, this file, `ARCHITECTURE-CONTRACT.md`, and `ACCEPTANCE.md`.
2. Inspect Timeline tree `tree-c2e0705d2bd37870`; do not mark tasks done based only on generated files.
3. Check agent results and outstanding integration points. Re-run static inspection only; no local compilation.
4. Re-read `ACCEPTANCE.md` for the successful six-platform run, real test counts, package smoke evidence, and remaining real-QQ limits. Do not repeat local compilation.
5. Record exact CI run URLs/results, platform/RID status and real-QQ blockers.
6. Review `docs/INDEPENDENT-REVIEW.md` together with `docs/REVIEW-RESOLUTION.md`; the latter records intentional limitations such as the Int64 message-ID extension and unsigned artifacts.

## Known risks carried from upstream

- UWP dispatcher, storage and DataProtection coupling must be removed, not hidden behind Windows-only builds.
- Native CTest passed on all six CI platforms; the downloaded Linux ARM64 doctor self-check ran 491 core checks. This still does not verify QQ login.
- Existing classic protocol accepts non-TLS TCP by design; certificate validation is never disabled for HTTP resources.
- Upstream downloads accepted arbitrary domains and could forward cookies; QQBot requires a central SSRF-safe resource service.
- Group notices, request flags, remote recalls, voice/video, forwarding and other gaps require protocol evidence, not synthetic success.
