# Session State

**Last session:** 2026-12-03
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.6, CI and pin hygiene (#711, #582, #716, #717, #562, plus #765), `[status: active]`.
- Design: `docs/superpowers/specs/2026-12-03-phase-19.6-design.md`, approved.
- Plan: `docs/superpowers/plans/2026-12-03-phase-19.6-ci-and-pin-hygiene.md`, approved by the owner on 2026-12-03. Tasks 1–7 are ticked.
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

1. `resume-work`, then `start-next-phase`. 19.6 is active and its plan exists, so it continues execution with the subagent-driven method. Do not re-run Tasks 1–6.
2. **Task 7 is done.** Stage 1 is frozen at `c7dfd3ad`. `reviewDecision` still reads CHANGES_REQUESTED from the first review; every thread is resolved, and CodeRabbit skips draft PRs, so ask it once with `@coderabbitai review` when the PR leaves draft.
3. **Next is Task 8:** the red worklist.
   - Inputs: #717's 42 cells, the cells citing every file that 19.6 edited, and §1 plus §5's wrapped-fact list.
   - Carry: R14 now reds `:349`, so `LogPrivacyDriftTests`' count needs its own red, such as W1 on `warn`.
   - Row 5 of §1 is timing-shaped, recorded as k of n.
4. **Then the reds by route:** Task 9 .NET, Task 10 JVM, Task 11 Android, Task 12 iOS. Take a fresh session at each route boundary.
5. **Standing rules:**
   - No Claude signature, no `Co-Authored-By` trailer and no session link.
   - No closing keywords. The PR body says "to be closed".
   - Ask with AskUserQuestion, with one option marked (Recommended).
   - Execution is subagent-driven, and every dispatch names its model.
   - Subagents never push, never dispatch CI and never run a full suite.
   - Run one `dotnet test` at a time, always as a direct command. If the test-guard denies it, wait.
   - Never `pkill -f`, and never `&` in Bash.
   - A change to `ci.yml`'s .NET count also changes the README row.
   - iOS regressions (#753) wait for 19.7.
   - Release PR #745 is the owner's call.
