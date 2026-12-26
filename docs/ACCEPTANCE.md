# Acceptance ledger

As of 2026-12-26, QQBot is source-in-progress. No local build, GitHub Actions run, package build or real QQ login has been performed in this task. Counts below describe the current ledger, not inferred results.

## Status definitions

- **Passed**: command/test ran and evidence is linked.
- **Failed**: command/test ran and did not meet its assertion.
- **Skipped**: intentionally not run for a documented reason.
- **Blocked**: cannot run until a dependency, permission or environment is available.
- **Not Verified**: source exists but there is no execution evidence.

## Execution ledger

| Item | Status | Evidence / blocker |
| --- | --- | --- |
| Local .NET build | Skipped | User explicitly prohibited local compilation |
| GitHub Actions build/test | Not Verified | Workflow/remote run pending |
| Native 491 upstream vectors in QQBot | Not Verified | Preserved vectors; CI execution pending |
| Windows x64/ARM64 packages | Not Verified | Actions runner required |
| Linux x64/ARM64 packages | Not Verified | Actions runner required |
| macOS x64/ARM64 packages | Not Verified | Actions runner required |
| Real QQ scan/login/message send-receive | Blocked | Requires user-authorized test account and human scan |
| Third-party framework against QQBot | Not Verified | Requires running Host; no real account |
| Simulated OneBot protocol compatibility | Not Verified | Automated tests pending |
| Code signing | Blocked | No signing credentials or authorization |
| Public repository/release | Skipped | User prohibited public publication |

## Test count policy

Passed/failed/skipped counts are populated from actual CI output. Until then the count is **0 executed**, not “all passing”. Source-level test methods are listed separately and never counted as executed.
