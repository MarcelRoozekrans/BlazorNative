# Session State

**Last session:** 2026-12-03
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.6, CI and pin hygiene (#711, #582, #716, #717, #562, plus #765), `[status: active]`.
- Design: `docs/superpowers/specs/2026-12-03-phase-19.6-design.md`, approved.
- Plan: `docs/superpowers/plans/2026-12-03-phase-19.6-ci-and-pin-hygiene.md`, approved by the owner on 2026-12-03. Tasks 1–8 are ticked.
- Record: `docs/plans/2026-12-03-phase-19.6-record.md`.

**Branch:** `feat/19.6-ci-and-pin-hygiene`. Draft PR **#768**, retitled `fix: phase 19.6 CI and pin hygiene`, the format that pr-title and footer-check need. Another worktree may hold the branch. If so, work on a local alias and push with `git push origin HEAD:feat/19.6-ci-and-pin-hygiene`.

## Current Position

- **Stage 1 (edits) is done and reviewed.** Each task had its own review, then a whole-branch final review, one fix wave and a scoped re-review.
- **Freeze: `c7dfd3ad`.** CodeRabbit's three rounds are handled and every thread is resolved. Fixes moved `scripts/android-relaunch-check.sh` (all-empty capture now fails, with fixtures) and comments in `BnNotificationsTests.swift`; the last commit is README only. Lanes on `452238d0` were green at attempt 1. On `c7dfd3ad` ci and ios failed once at attempt 1 (a Maven download of `jna`, and an iOS flake filed as #770) and passed at attempt 2. Record §3 has the run ids.
- **Counts:**
  - .NET: 3150, up from 3136 on `main`. The local solution run gave 3150 passed and 0 failed.
  - iOS XCTest: 318, up from 315.
  - Android instrumented: still 280.
  - JVM: unchanged.
- **What Stage 1 built:**
  - **#711:** every fact that blocks on a FaultNotice wait runs through `OffPool.Run`, 79 facts. `ThrowIfOnPool` guards `WaitUntil` and `WaitForNoticeSends`. `TearDown` resets whatever is thrown, and a pin covers that.
  - **#582:** `scripts/android-relaunch-check.sh`, with fixtures and a self-test. The capped allowlist `.github/android-recreating-tests.txt` has 15 entries. The lane has its steps, and a .NET drift test checks the list.
  - **#716:** the iOS trace text and its comments.
  - **#562:** two sites reworded or removed, the floors ruling, and the record's §1 site table: 31 sites, 29 reddable, 25 on .NET, 2 on JVM and 2 on Android.
  - **#765:** the geolocation double-answer is fixed, with a pin and two controls. The 10× repeat run passed 10/10 on the fix and 1/10 on the base. The owner split the schedule flake off to **#769**.
- **Stage 1 rulings:** record §8.

## Open Decisions

- **#717 remainder acceptance:** comes to the owner in Task 14, on the issue.

## Blockers

- None.

## Recommended Next Step

1. **Task 8 is done** (`5a125218`): record §4 holds the red worklist, 79 cells to re-run (36 #717, 37 #711, 6 staled by Stage 1) and 6 remainder (`:555`, `:556`, `:557`, `:558`, `:559`, `:621`). Rows by route: .NET 49, JVM 8, Android 6, iOS 9. The owner ruled on 2026-12-03: `:568`, `:591` and `:595` re-run, and the six Stage-1-staled cells (`:606`, `:611`, `:612`, `:636`, `:637`, `:639`) are in. `OffPool.cs` stales nothing (doc-comment only). Row A5 should pick an allowlist entry other than the `old_pages_frame` one, so it does not also red the drift test.
2. **Next is Task 9, .NET reds** (§4.5 .NET rows): sonnet subagent, about 15 rows per chunk, one after another, never parallel. One `dotnet test` at a time as a direct command. Commit per chunk, then a fresh session for Task 10 JVM.
3. **Then:** Task 10 JVM, Task 11 Android, Task 12 iOS, Task 13 re-stale check, Task 14 closing. Fresh session at each route boundary.
4. **Standing rules:**
   - No Claude signature, no `Co-Authored-By` trailer and no session link.
   - No closing keywords. The PR body says "to be closed".
   - Ask with AskUserQuestion, with one option marked (Recommended).
   - Execution is subagent-driven, and every dispatch names its model.
   - Subagents never push, never dispatch CI and never run a full suite.
   - Never `pkill -f`, and never `&` in Bash.
   - A change to `ci.yml`'s .NET count also changes the README row.
   - PR #768 is a draft; CodeRabbit skips drafts, so request `@coderabbitai review` once when it leaves draft. Do not merge.
   - iOS regressions (#753) wait for 19.7.
   - Release PR #745 is the owner's call.
