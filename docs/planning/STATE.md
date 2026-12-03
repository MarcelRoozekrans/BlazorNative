# Session State

**Last session:** 2026-12-04
**Milestone:** 19, 1.0 Readiness and Performance, `[status: active]` since 2026-11-17.
**Phase:** 19.6, CI and pin hygiene (#711, #582, #716, #717, #562, plus #765), `[status: active]`.
- Design: `docs/superpowers/specs/2026-12-03-phase-19.6-design.md`, approved.
- Plan: `docs/superpowers/plans/2026-12-03-phase-19.6-ci-and-pin-hygiene.md`, approved by the owner on 2026-12-03. Tasks 1–12 are ticked.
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

1. **Task 8 was done** (`5a125218`): record §4 holds the red worklist, 79 cells to re-run (36 #717, 37 #711, 6 staled by Stage 1) and 6 remainder (`:555`, `:556`, `:557`, `:558`, `:559`, `:621`). Rows by route: .NET 49, JVM 8, Android 6, iOS 9. The owner ruled on 2026-12-03: `:568`, `:591` and `:595` re-run, and the six Stage-1-staled cells (`:606`, `:611`, `:612`, `:636`, `:637`, `:639`) are in. `OffPool.cs` stales nothing (doc-comment only). Row A5 should pick an allowlist entry other than the `old_pages_frame` one, so it does not also red the drift test.
2. **Task 9 is done** (`21de1966`): record §4.8 to §4.11 hold the .NET reds, all 49 rows (N1 to N49), in four commits. Every row reds. Findings for Task 14 and the owner, all in the sections:
   - **Stale register text, red found by a nearest equivalent:** N10 (`Done` removal alone is green; `FinishWhenSettled` also marks it), 16.7 M7 (`BackHoldProbe` guard green at HEAD; the mount guard still reds at `NativeRenderer.cs:282`), 17.1 N1 (reds at `TearDown`'s `:187`, not the anchor `:674`), p3 alone (green since 19.5; reds only as p3+), 18.1-S3.
   - **Survivors:** N13's `SendBackState` try/catch removal (18 facts green, maybe equivalent, unproven), N15 E20 (no fact separates a per-call-site key from a per-instance one), N19 F1 (equivalent per its cell).
   - **Not reproducible or not run:** 17.5 M1 and 18.8 G-M1 (600 s sleeper), 17.3 M5 to M7 (no recorded mutation), 16.7 M9 to M14 (not in N28's filter), mutants whose target is gone.
   - Task 9 Steps 2 and 3 are covered by N39, N40 and N44, all red at the expected lines.
   - Decide in Task 14 whether the survivors and stale texts become register edits or a filed issue.
3. **Task 10 is done** (`efbc7307`): record §4.12 holds the JVM reds, rows J1 to J8, 31 mutants. Every row reds except one cited red:
   - **Method, reusable for Tasks 11 and 12:** each mutant set ran on a scratch ref with a throwaway draft PR (#771 to #774) whose base was this branch, so the device lanes stayed off. Its `ci.yml` turned `.NET tests` off and replaced the JVM step with a loop that applies each patch alone, runs the class, reads the JUnit XML and reverts. All PRs are closed and the refs deleted.
   - **Finding for Task 14:** `:581`'s "the pre-16.1 shutdown body reds it" is green on HEAD. Since 17.3, the registration hold and the replacing mount dispose the old root. The gate-and-join mutant still reds `:98`. Also: J3's subject is .NET (`HostSession.Shutdown`), not the Kotlin file row J3 named; J1-a also reds the 16.7 inline test at `:129`; J4-F1's second failure is at `:125`; 562-5 redded 3 of 3.
4. **Task 11 is done** (`7c6b314a`): record §4.13 holds the Android reds, A1 to A6, 39 mutants plus 2 follow-ups, in 3 lane runs, each at attempt 1 with `headSha` checked. Every scratch ref is deleted. Every row reds. Findings for Task 14 and the owner, all in §4.13:
   - **A4, stale subject:** 17.7 M1, `onDestroy`'s `retire()` removed, is green 2 of 2. Since 18.4 (`0b430432`) the recreated Activity's boot thread also retires the older runtime, `MainActivity.kt:479`. Removing both reds `:165`; removing only the boot one is green. The cell's subject and `:165`'s message name only `onDestroy`.
   - **A2:** the four mutants that skip `afterAuth` leak the key's hold. The pin reds first, but the lane's JUnit XML keeps only the `@After` held-key failure; the pin's red is in the logcat.
   - **A6** also fails the `no-records` fixture. A3-S4 reds in `Poll.kt:105` only. §4.5 filed Q1 to Q3b under A3; they are A4's.
   - **Method, reusable for Task 12:** one scratch run with a matrix: `publish-so` per .NET mutant (patch applied before the publish), one emulator job per manifest running `scratch/loop.sh` (apply, filtered `connectedAndroidTest`, revert). Read the first red from the logcat's `TestRunner: failed` block, not the XML.
5. **Task 12 is done** (`docs(19.6): iOS reds`): record §4.14 holds the iOS reds, I1 to I9, 34 mutants in one run, 47190255767, attempt 1, `headSha` checked. The scratch ref is deleted. Every row reds, and each expected green held: A11b, A14 and A16. Findings for Task 14, all in §4.14:
   - **I4, stale register text:** 17.5 S1 reds 3 tests, not "6 in all". The cell `:623` and the 17.5 record miscounted.
   - **I9-b reds both #765 controls**, not one. I9-a's red is at `:317`, not `:316`.
   - **I1-161-ARM**, the reconstructed 16.1 red, enters `BnFaultNoticeTests.swift:119`, which 16.6 listed as entered by no row.
   - **A14 still keeps the hold** after #575 changed `BackHoldProbe.Hold`.
   - **Method, reusable:** a `plan` job feeds a matrix from `scratch/matrix.json`. There are three Swift jobs, each running `scratch/loop.sh`: `BASE`, then apply, `xcodebuild test -only-testing`, revert. Each .NET mutant gets its own job, with the patch applied before the publish.
6. **Task 13 is done** (`d14caf5b`): record §4.15. No commit after any route's reds touched `src`, `tests`, `templates`, `.github` or `scripts`, so nothing was re-staled or re-run.
7. **Task 14 Steps 1 and 2 are done** (`074ecb6e`):
   - **Survivors, owner ruled fix in 19.6:** N13 is an equivalent mutant, proved by reading (record §4.16). E20 is closed by a new pin, `SlowHandlerFrameworkKeyTests`, red under E20 and under its own anchor mutants. The .NET count is 3150 → 3152 in `ci.yml` and the README.
   - **Reds the re-run cells still owed:** record §4.17. Task 9 had run only the #562 site mutants of `:611` and `:612`, and skipped cited reds in `:553`, `:595`, `:617` and `:618`. All now run, all red, no survivor.
   - **Register:** every re-run cell cites its 19.6 red, no `Stale, named in 18.11` text is left, and five rows were added for 19.6's new pins.
   - **#717 remainder:** six cells, posted on #717 and accepted by the owner (comments 7392495574 and 7392503803). The cells link the list.
8. **Task 14 Step 3 is done, except CodeRabbit's verdict.** #768 is ready, not draft, and its body lists #711, #582, #716, #717, #562 and #765 as "to be closed".
   - Lanes: every workflow green at attempt 1 on `0ccf284f`, `headSha` checked (ci, ios, android-instrumented, baseline-checks, commitlint).
   - CodeRabbit's review of the ready PR found one real Minor: unescaped `||` in register row `:620` split the cell. Fixed in `0ccf284f` with the pre-existing `[BN|W|BnLog]` in `:624`; the thread is answered and resolved, 0 open.
   - **`reviewDecision` is still CHANGES_REQUESTED**, from that review. `@coderabbitai review` was refused: rate-limited, and it does not re-review seen commits. `mergeStateStatus` is BEHIND `main`.
9. **Next, on the owner's "Merged ?":** update the branch from `main` (that push gets an incremental CodeRabbit review, which should replace the CHANGES_REQUESTED), parse-check the squash message, wait for lanes and an APPROVED or cleared review, squash-merge, verify. Then **Task 14 Step 4:** comment the record link at the merge commit on #711, #582, #716, #562, #765 and #717 and close each (#717's acceptance is on it, comments 7392495574 and 7392503803), and run `complete-phase` for 19.6 in its own PR, ticking the M19 DoD lines for #711, #582, #716, #717 and #562 in `docs/planning/MILESTONE.md`.
10. **Standing rules:**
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
