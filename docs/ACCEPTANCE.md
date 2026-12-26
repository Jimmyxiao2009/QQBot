# Acceptance ledger

As of 2026-12-26, QQBot has an alpha source implementation and CI/package configuration. No local build, GitHub Actions run, package build or real QQ login has been performed in this task. Counts below describe the current ledger, not inferred results.

## Status definitions

- **Passed**: command/test ran and evidence is linked.
- **Failed**: command/test ran and did not meet its assertion.
- **Skipped**: intentionally not run for a documented reason.
- **Blocked**: cannot run until a dependency, permission or environment is available.
- **Not Verified**: source exists but there is no execution evidence.

## Execution ledger

| Item | Status | Evidence / blocker |
| --- | --- | --- |
| Structured XML/JSON/YAML and solution project-reference checks | Passed | `python3 scripts/check-source.py`; static only |
| Non-vendored `git diff --check` | Passed | Third-party micro-ecc whitespace preserved verbatim |
| Packaging shell syntax and macOS plist template | Passed | `bash -n scripts/package.sh`; static XML parse; no package was built |
| Native all-path static vector inventory | Passed | 491 current-source paths match 491 upstream paths; C tests not executed |
| Independent static security review | Passed | `INDEPENDENT-REVIEW.md` and `REVIEW-RESOLUTION.md`; not a build result |
| Local .NET build | Skipped | User explicitly prohibited local compilation |
| GitHub Actions build/test | Blocked | Private remote push succeeded; CI run [51958459827](https://github.com/Jimmyxiao2009/QQBot/actions/runs/51958459827) was rejected before job startup: recent account payments failed or spending limit needs increase |
| GitHub CodeQL analysis | Blocked | Run [51958459861](https://github.com/Jimmyxiao2009/QQBot/actions/runs/51958459861) was rejected before job startup for the same billing/spending-limit reason |
| Native 491 upstream vectors in QQBot | Not Verified | Preserved vectors; CI execution pending |
| Windows x64/ARM64 packages | Not Verified | Actions runner required |
| Linux x64/ARM64 packages | Not Verified | Actions runner required |
| macOS x64/ARM64 packages | Not Verified | Actions runner required |
| Real QQ scan/login/message send-receive | Blocked | Requires user-authorized test account and human scan |
| Third-party framework against QQBot | Not Verified | Requires running Host; no real account |
| Simulated OneBot protocol compatibility | Not Verified | Automated tests pending |
| Host security/IPC/supervisor regression suite | Not Verified | Declaration and static review complete; CI execution pending |
| Code signing | Blocked | No signing credentials or authorization |
| Public repository/release | Skipped | User prohibited public publication |

## Test count policy

Passed/failed/skipped counts are populated from actual CI output. Until then the count is **0 executed**, not “all passing”. Source-level test methods are listed separately and never counted as executed.

Current source inventory: **420** xUnit `[Fact]`/`[Theory]` methods across nine test projects. Theory rows may expand to more CI cases; this is not a passed count.

## Source scope delivered

- Nine production modules, nine test projects, `.NET 10` solution and six-RID GitHub Actions matrix.
- OneBot API catalog: 38 public actions; unsupported actions return explicit failures.
- Source archives and binary packages are not built locally. `artifacts/packages/` has no deliverable until a successful CI run.
- Remaining review risks, intentional extensions and external verification items are recorded in [REVIEW-RESOLUTION.md](REVIEW-RESOLUTION.md).
